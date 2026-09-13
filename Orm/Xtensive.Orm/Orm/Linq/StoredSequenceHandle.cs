// Copyright (C) 2024 Xtensive LLC.
// This code is distributed under MIT license terms.
// See the License.txt file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;
using Xtensive.Core;
using Xtensive.Orm.Providers;
using Xtensive.Orm.Services;
using Xtensive.Tuples;
using Tuple = Xtensive.Tuples.Tuple;

namespace Xtensive.Orm.Linq
{
  /// <summary>
  /// Holds the state of a sequence materialized into a temporary table by
  /// <see cref="QueryEndpoint.StoreInTempTable{TElement}(IEnumerable{TElement})"/>.
  /// </summary>
  /// <remarks>
  /// Unlike <see cref="QueryEndpoint.Store{TElement}"/>, which defers everything to query execution
  /// and therefore creates, fills and clears a temporary table on every enumeration,
  /// this handle creates and fills the table immediately and keeps it alive until it is disposed.
  /// Queries translated while the handle is alive only reference the table, so the same stored
  /// sequence can be used any number of times without repeating the table lifecycle.
  /// </remarks>
  internal sealed class StoredSequenceHandle : IDisposable, IAsyncDisposable
  {
    private const string ColumnNamePattern = "C{0}";

    private readonly Session session;
    private readonly Transaction transaction;
    private readonly TemporaryTableDescriptor descriptor;

    /// <summary>
    /// Whether this handle is responsible for dropping the table. A session scoped handle is not:
    /// the storage removes such a table itself when the connection is closed.
    /// </summary>
    private readonly bool ownsTable;

    private bool released;
    private bool tableDropped;
    private bool invalidatedByTransaction;

    /// <summary>
    /// Gets the logical name of the temporary table holding the data.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the type of the stored sequence element.
    /// </summary>
    public Type ItemType { get; }

    /// <summary>
    /// Gets the descriptor of the tuples the source items were converted to.
    /// </summary>
    public TupleDescriptor TupleDescriptor { get; }

    /// <summary>
    /// Gets the expression projecting a tuple read from the temporary table back to <see cref="ItemType"/>.
    /// </summary>
    public Expression ItemExpression { get; }

    /// <summary>
    /// Gets the names of the temporary table columns.
    /// </summary>
    /// <remarks>
    /// <c>SqlCompiler</c> derives physical column names of a temporary table from the columns of
    /// <see cref="Rse.RecordSetHeader"/>, so the header built for this handle must use exactly these
    /// names. Otherwise the generated <c>SELECT</c> would not match the already created table.
    /// </remarks>
    public string[] ColumnNames { get; }

    /// <summary>
    /// Gets the expression producing the stored tuples.
    /// </summary>
    /// <remarks>
    /// The table is filled once, when the handle is created, so this is never enumerated during query
    /// execution. It is kept because <see cref="Rse.Providers.RawProvider"/> is still part of the
    /// translated tree: the record set pipeline needs it to prune and remap the columns of the store.
    /// </remarks>
    public Expression<Func<ParameterContext, IEnumerable<Tuple>>> TupleSource { get; }

    /// <summary>
    /// Ensures that the temporary table behind this handle still exists.
    /// </summary>
    /// <exception cref="InvalidOperationException">The handle is disposed, or the transaction
    /// it was created in has been completed.</exception>
    internal void EnsureUsable()
    {
      if (released) {
        throw new InvalidOperationException(invalidatedByTransaction
          ? Strings.ExStoredSequenceIsNotValidAnymore
          : Strings.ExStoredSequenceIsDisposed);
      }

      // A session scoped table is never released explicitly, but it still dies with the connection,
      // and the connection is closed when the transaction it was created in completes.
      if (transaction != null && transaction.State != TransactionState.Active) {
        throw new InvalidOperationException(Strings.ExStoredSequenceIsNotValidAnymore);
      }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
      if (!ownsTable || released) {
        return;
      }

      released = true;
      DropTable();
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
      if (!ownsTable || released) {
        return default;
      }

      released = true;
      return DropTableAsync();
    }

    internal static StoredSequenceHandle Create<TElement>(
      Session session, IEnumerable<TElement> source, bool ownsTable)
    {
      var handle = Build(session, source, ownsTable);
      handle.CreateAndFill(handle.TupleSource.CachingCompile());
      return handle;
    }

    internal static async ValueTask<StoredSequenceHandle> CreateAsync<TElement>(
      Session session, IEnumerable<TElement> source, bool ownsTable, CancellationToken token)
    {
      var handle = Build(session, source, ownsTable);
      await handle.CreateAndFillAsync(handle.TupleSource.CachingCompile(), token).ConfigureAwait(false);
      return handle;
    }

    private static StoredSequenceHandle Build<TElement>(Session session, IEnumerable<TElement> source, bool ownsTable)
    {
      ArgumentValidator.EnsureArgumentNotNull(session, nameof(session));
      ArgumentValidator.EnsureArgumentNotNull(source, nameof(source));
      session.EnsureNotDisposed();

      var temporaryTableManager = session.Domain.Handler.TemporaryTableManager;
      if (!temporaryTableManager.Supported) {
        throw new NotSupportedException(Strings.ExTemporaryTablesAreNotSupportedByCurrentStorage);
      }

      var transaction = session.Transaction;
      if (transaction == null && ownsTable) {
        // An owned table has to be dropped explicitly, and the caller can only rely on it staying
        // alive for as long as the connection does, which is exactly the transaction boundary.
        throw new InvalidOperationException(Strings.ExStoredSequenceRequiresActiveTransaction);
      }

      var converter = ItemToTupleConverter.BuildConverter(
        typeof(TElement),
        null,
        (Func<ParameterContext, IEnumerable<TElement>>) (_ => source),
        session.Domain.Model,
        Expression.Constant(source));

      var name = Guid.NewGuid().ToString();
      var columnNames = BuildColumnNames(converter.TupleDescriptor.Count);
      var descriptor = temporaryTableManager.BuildDescriptor(
        session.StorageNode.Mapping, name, converter.TupleDescriptor, columnNames);

      return new StoredSequenceHandle(session, transaction, ownsTable, typeof(TElement), name, descriptor,
        converter.TupleDescriptor, columnNames, converter.Expression, converter.GetEnumerable());
    }

    private static string[] BuildColumnNames(int count)
    {
      if (count == 0) {
        return Array.Empty<string>();
      }

      var names = new string[count];
      for (var i = 0; i < count; i++) {
        names[i] = string.Format(ColumnNamePattern, i);
      }

      return names;
    }

    private void CreateAndFill(Func<ParameterContext, IEnumerable<Tuple>> tupleSource)
    {
      try {
        _ = session.Services.Demand<ISqlExecutor>().ExecuteNonQuery(descriptor.CreateStatement);
        session.Services.Demand<IProviderExecutor>()
          .Store(descriptor, tupleSource(new ParameterContext()), new ParameterContext());
        RegisterTransactionGuard();
      }
      catch {
        released = true;
        DropTable();
        throw;
      }
    }

    private async ValueTask CreateAndFillAsync(Func<ParameterContext, IEnumerable<Tuple>> tupleSource, CancellationToken token)
    {
      try {
        _ = await session.Services.Demand<ISqlExecutor>()
          .ExecuteNonQueryAsync(descriptor.CreateStatement, token).ConfigureAwait(false);
        await session.Services.Demand<IProviderExecutor>()
          .StoreAsync(descriptor, tupleSource(new ParameterContext()), new ParameterContext(), token)
          .ConfigureAwait(false);
        RegisterTransactionGuard();
      }
      catch {
        released = true;
        await DropTableAsync().ConfigureAwait(false);
        throw;
      }
    }

    private void RegisterTransactionGuard()
    {
      if (!ownsTable) {
        // Nothing to guard: the storage drops a session scoped temporary table itself
        // when the connection is closed.
        return;
      }

      // A temporary table lives only as long as the connection it was created on,
      // and the connection is closed once the transaction completes.
      session.Services.Demand<TransactionMonitor>()
        .SetValue(new Disposable(_ => OnTransactionEnded()));
    }

    private void OnTransactionEnded()
    {
      if (released) {
        return;
      }

      released = true;
      invalidatedByTransaction = true;
      DropTable();
    }

    private void DropTable()
    {
      if (tableDropped || session.IsDisposed) {
        return;
      }

      tableDropped = true;
      try {
        _ = session.Services.Demand<ISqlExecutor>().ExecuteNonQuery(descriptor.DropStatement);
      }
      catch (Exception) {
        // The table is connection scoped, so it is already gone when the connection was closed.
        // Reporting that from Dispose would mask the original reason the handle is being released.
      }
    }

    private async ValueTask DropTableAsync()
    {
      if (tableDropped || session.IsDisposed) {
        return;
      }

      tableDropped = true;
      try {
        _ = await session.Services.Demand<ISqlExecutor>()
          .ExecuteNonQueryAsync(descriptor.DropStatement).ConfigureAwait(false);
      }
      catch (Exception) {
        // See DropTable.
      }
    }

    private StoredSequenceHandle(Session session, Transaction transaction, bool ownsTable, Type itemType,
      string name, TemporaryTableDescriptor descriptor, TupleDescriptor tupleDescriptor, string[] columnNames,
      Expression itemExpression, Expression<Func<ParameterContext, IEnumerable<Tuple>>> tupleSource)
    {
      this.session = session;
      this.transaction = transaction;
      this.ownsTable = ownsTable;
      this.descriptor = descriptor;
      ItemType = itemType;
      Name = name;
      TupleDescriptor = tupleDescriptor;
      ColumnNames = columnNames;
      ItemExpression = itemExpression;
      TupleSource = tupleSource;
    }
  }
}
