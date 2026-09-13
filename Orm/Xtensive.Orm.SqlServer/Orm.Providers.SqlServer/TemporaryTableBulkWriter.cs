// Copyright (C) 2024 Xtensive LLC.
// This code is distributed under MIT license terms.
// See the License.txt file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;
using Xtensive.Sql;
using Tuple = Xtensive.Tuples.Tuple;
using SqlConnection = Microsoft.Data.SqlClient.SqlConnection;

namespace Xtensive.Orm.Providers.SqlServer
{
  /// <summary>
  /// Fills temporary tables with <see cref="SqlBulkCopy"/> instead of batched <c>INSERT</c> statements.
  /// </summary>
  /// <remarks>
  /// <para>
  /// Values are converted with the very same <see cref="TypeMapping.BindValue"/> the <c>INSERT</c> path
  /// uses, so a bulk load writes exactly what a batched insert would have written - including the
  /// provider specific conversions such as <see cref="TimeSpan"/> becoming ticks in a <c>bigint</c>
  /// column, <see cref="char"/> becoming a string, or the unsigned integer widenings.
  /// </para>
  /// <para>
  /// Rows are handed to <see cref="SqlBulkCopy"/> through a forward only <see cref="IDataReader"/>
  /// over the source tuples, so the whole sequence is never copied into memory as a <see cref="DataTable"/>.
  /// </para>
  /// </remarks>
  public class TemporaryTableBulkWriter : Providers.TemporaryTableBulkWriter
  {
    /// <summary>
    /// Number of rows <see cref="SqlBulkCopy"/> sends to the server in one batch.
    /// </summary>
    private const int BatchSize = 10000;

    /// <inheritdoc/>
    public override bool IsSupported =>
      Handlers.ProviderInfo.Supports(ProviderFeatures.BulkCopyTemporaryTables);

    /// <inheritdoc/>
    public override bool CanStore(TemporaryTableDescriptor descriptor) => CreatePlan(descriptor) != null;

    /// <inheritdoc/>
    public override bool TryStore(DbConnection connection, DbTransaction transaction,
      TemporaryTableDescriptor descriptor, IEnumerable<Tuple> tuples)
    {
      if (connection is not SqlConnection sqlConnection) {
        return false;
      }

      var plan = CreatePlan(descriptor);
      if (plan == null) {
        return false;
      }

      Write(sqlConnection, transaction as SqlTransaction, plan, tuples, false, CancellationToken.None)
        .GetAwaiter().GetResult();
      return true;
    }

    /// <inheritdoc/>
    public override async Task<bool> TryStoreAsync(DbConnection connection, DbTransaction transaction,
      TemporaryTableDescriptor descriptor, IEnumerable<Tuple> tuples, CancellationToken token)
    {
      if (connection is not SqlConnection sqlConnection) {
        return false;
      }

      var plan = CreatePlan(descriptor);
      if (plan == null) {
        return false;
      }

      await Write(sqlConnection, transaction as SqlTransaction, plan, tuples, true, token).ConfigureAwait(false);
      return true;
    }

    /// <summary>
    /// Checks that every column can be bulk loaded and prepares the per column mappings.
    /// Returns <see langword="null"/> when bulk load is not applicable, so that the caller
    /// falls back to <c>INSERT</c> statements without having written anything.
    /// </summary>
    private Plan CreatePlan(TemporaryTableDescriptor descriptor)
    {
      var tupleDescriptor = descriptor.TupleDescriptor;
      var columnNames = descriptor.ColumnNames;
      if (tupleDescriptor.Count == 0
        || columnNames == null
        || columnNames.Count != tupleDescriptor.Count
        || string.IsNullOrEmpty(descriptor.PhysicalName)) {
        return null;
      }

      var mappings = new TypeMapping[tupleDescriptor.Count];
      var columnTypes = new Type[tupleDescriptor.Count];
      for (var i = 0; i < mappings.Length; i++) {
        TypeMapping mapping;
        Type columnType;
        try {
          mapping = Handlers.StorageDriver.GetTypeMapping(tupleDescriptor[i]);
          columnType = GetColumnType(mapping.MapType().Type);
        }
        catch (NotSupportedException) {
          // Either the CLR type has no storage mapping at all, or the SQL type has no bulk copyable
          // .NET counterpart - spatial types fall here. Not an error, just not our path.
          return null;
        }

        if (columnType == null) {
          return null;
        }

        mappings[i] = mapping;
        columnTypes[i] = columnType;
      }

      return new Plan(descriptor.PhysicalName, columnNames, mappings, columnTypes);
    }

    private Type GetColumnType(SqlType sqlType)
    {
      Type type;
      try {
        type = Handlers.StorageDriver.MapSqlType(sqlType);
      }
      catch (NotSupportedException) {
        // The reverse mapping table has no entry for DateTimeOffset, although the forward one does.
        return sqlType == SqlType.DateTimeOffset ? typeof(DateTimeOffset) : null;
      }

      // Bulk copy speaks the ADO.NET representations, not the newer BCL date and time types.
      if (type == typeof(DateOnly)) {
        return typeof(DateTime);
      }

      return type == typeof(TimeOnly) ? typeof(TimeSpan) : type;
    }

    private static async ValueTask Write(SqlConnection connection, SqlTransaction transaction, Plan plan,
      IEnumerable<Tuple> tuples, bool isAsync, CancellationToken token)
    {
      using var bulkCopy = new SqlBulkCopy(connection, SqlBulkCopyOptions.Default, transaction) {
        DestinationTableName = plan.PhysicalName,
        BatchSize = BatchSize,
      };

      for (var i = 0; i < plan.ColumnNames.Count; i++) {
        bulkCopy.ColumnMappings.Add(new SqlBulkCopyColumnMapping(i, plan.ColumnNames[i]));
      }

      using var reader = new TupleReader(plan, tuples);
      if (isAsync) {
        await bulkCopy.WriteToServerAsync(reader, token).ConfigureAwait(false);
      }
      else {
        bulkCopy.WriteToServer(reader);
      }
    }

    private sealed class Plan
    {
      public readonly string PhysicalName;
      public readonly IReadOnlyList<string> ColumnNames;
      public readonly TypeMapping[] Mappings;
      public readonly Type[] ColumnTypes;

      public Plan(string physicalName, IReadOnlyList<string> columnNames,
        TypeMapping[] mappings, Type[] columnTypes)
      {
        PhysicalName = physicalName;
        ColumnNames = columnNames;
        Mappings = mappings;
        ColumnTypes = columnTypes;
      }
    }

    /// <summary>
    /// A forward only reader exposing stored tuples as rows of the temporary table.
    /// </summary>
    private sealed class TupleReader : IDataReader
    {
      private readonly Plan plan;
      private readonly IEnumerator<Tuple> tuples;
      private readonly SqlParameter probe = new SqlParameter();

      private Tuple current;

      public TupleReader(Plan plan, IEnumerable<Tuple> tuples)
      {
        this.plan = plan;
        this.tuples = tuples.GetEnumerator();
      }

      public int FieldCount => plan.ColumnNames.Count;

      public bool IsClosed { get; private set; }

      public int Depth => 0;

      public int RecordsAffected => -1;

      public object this[int index] => GetValue(index);

      public object this[string name] => GetValue(GetOrdinal(name));

      public bool Read()
      {
        if (!tuples.MoveNext()) {
          return false;
        }

        current = tuples.Current;
        return true;
      }

      public bool NextResult() => false;

      public string GetName(int i) => plan.ColumnNames[i];

      public Type GetFieldType(int i) => plan.ColumnTypes[i];

      public string GetDataTypeName(int i) => plan.ColumnTypes[i].Name;

      public int GetOrdinal(string name)
      {
        for (var i = 0; i < plan.ColumnNames.Count; i++) {
          if (string.Equals(plan.ColumnNames[i], name, StringComparison.Ordinal)) {
            return i;
          }
        }

        throw new IndexOutOfRangeException(name);
      }

      /// <summary>
      /// Binds the tuple field exactly the way a batched INSERT would and returns the result
      /// in the representation the column was declared with.
      /// </summary>
      public object GetValue(int i)
      {
        plan.Mappings[i].BindValue(probe, current.GetValueOrDefault(i));
        return Normalize(probe.Value, plan.ColumnTypes[i]);
      }

      public bool IsDBNull(int i) => ReferenceEquals(GetValue(i), DBNull.Value);

      public int GetValues(object[] values)
      {
        var count = Math.Min(values.Length, FieldCount);
        for (var i = 0; i < count; i++) {
          values[i] = GetValue(i);
        }

        return count;
      }

      public bool GetBoolean(int i) => (bool) GetValue(i);

      public byte GetByte(int i) => (byte) GetValue(i);

      public char GetChar(int i) => Convert.ToChar(GetValue(i), CultureInfo.InvariantCulture);

      public short GetInt16(int i) => (short) GetValue(i);

      public int GetInt32(int i) => (int) GetValue(i);

      public long GetInt64(int i) => (long) GetValue(i);

      public float GetFloat(int i) => (float) GetValue(i);

      public double GetDouble(int i) => (double) GetValue(i);

      public decimal GetDecimal(int i) => (decimal) GetValue(i);

      public DateTime GetDateTime(int i) => (DateTime) GetValue(i);

      public Guid GetGuid(int i) => (Guid) GetValue(i);

      public string GetString(int i) => (string) GetValue(i);

      public long GetBytes(int i, long fieldOffset, byte[] buffer, int bufferoffset, int length)
      {
        var value = (byte[]) GetValue(i);
        if (value == null || fieldOffset >= value.Length) {
          return 0;
        }

        var count = (int) Math.Min(value.Length - fieldOffset, Math.Min(length, buffer.Length - bufferoffset));
        Array.Copy(value, fieldOffset, buffer, bufferoffset, count);
        return count;
      }

      public long GetChars(int i, long fieldoffset, char[] buffer, int bufferoffset, int length)
      {
        var value = (string) GetValue(i);
        if (value == null || fieldoffset >= value.Length) {
          return 0;
        }

        var count = (int) Math.Min(value.Length - fieldoffset, Math.Min(length, buffer.Length - bufferoffset));
        value.CopyTo((int) fieldoffset, buffer, bufferoffset, count);
        return count;
      }

      public IDataReader GetData(int i) => throw new NotSupportedException();

      public DataTable GetSchemaTable() => null;

      public void Close() => Dispose();

      public void Dispose()
      {
        if (IsClosed) {
          return;
        }

        IsClosed = true;
        tuples.Dispose();
      }

      private static object Normalize(object bound, Type columnType)
      {
        if (bound == null || bound == DBNull.Value) {
          return DBNull.Value;
        }

        if (bound is DateOnly dateOnly) {
          return dateOnly.ToDateTime(TimeOnly.MinValue);
        }

        if (bound is TimeOnly timeOnly) {
          return timeOnly.ToTimeSpan();
        }

        // Widening the values the binder produced to the declared column type also covers boxed enums,
        // which the binder passes through unchanged.
        return bound.GetType() == columnType
          ? bound
          : Convert.ChangeType(bound, columnType, CultureInfo.InvariantCulture);
      }
    }
  }
}
