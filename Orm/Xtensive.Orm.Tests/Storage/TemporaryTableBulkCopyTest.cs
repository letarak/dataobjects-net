// Copyright (C) 2024 Xtensive LLC.
// This code is distributed under MIT license terms.
// See the License.txt file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Xtensive.Core;
using Xtensive.Orm.Configuration;
using Xtensive.Orm.Providers;
using Xtensive.Orm.Tests.Storage.TemporaryTableBulkCopyTestModel;

namespace Xtensive.Orm.Tests.Storage.TemporaryTableBulkCopyTestModel
{
  [HierarchyRoot]
  [KeyGenerator(KeyGeneratorKind.None)]
  public sealed class BulkCopyEntity : Entity
  {
    [Field, Key]
    public int Id { get; private set; }

    public BulkCopyEntity(Session session, int id)
      : base(session, id)
    {
    }
  }

  public enum SampleEnum : short
  {
    Zero = 0,
    One = 1,
    Two = 2,
  }

  /// <summary>
  /// Covers every CLR type <c>ItemToTupleConverter</c> accepts for a local collection, so that the
  /// bulk load path is checked against all the provider specific value conversions at once.
  /// </summary>
  /// <remarks>
  /// <see cref="DateOnly"/> is deliberately absent: <c>v10.ServerInfoProvider</c> assigns
  /// <c>types.DateOnly = DataTypeInfo.Empty</c>, so <c>SqlType.Date</c> is never registered and
  /// creating such a column fails on SQL Server 2008 and newer no matter how rows are written.
  /// </remarks>
  public sealed class AllTypesDto
  {
    public bool Bool { get; set; }

    public byte Byte { get; set; }

    public sbyte SByte { get; set; }

    public short Short { get; set; }

    public ushort UShort { get; set; }

    public int Int { get; set; }

    public uint UInt { get; set; }

    public long Long { get; set; }

    public ulong ULong { get; set; }

    public float Float { get; set; }

    public double Double { get; set; }

    public decimal Decimal { get; set; }

    public char Char { get; set; }

    public string String { get; set; }

    public DateTime DateTime { get; set; }

    public DateTimeOffset DateTimeOffset { get; set; }

    public TimeOnly TimeOnly { get; set; }

    public TimeSpan TimeSpan { get; set; }

    public Guid Guid { get; set; }

    public byte[] Bytes { get; set; }

    public SampleEnum Enum { get; set; }
  }

  public sealed class RowDto
  {
    public int Id { get; set; }

    public string Name { get; set; }
  }
}

namespace Xtensive.Orm.Tests.Storage
{
  /// <summary>
  /// Verifies that temporary tables are filled with a provider native bulk load where one exists,
  /// and that the bulk load writes exactly what the batched <c>INSERT</c> path would have written.
  /// </summary>
  [TestFixture]
  public class TemporaryTableBulkCopyTest : AutoBuildTest
  {
    /// <summary>
    /// Deliberately larger than <c>TemporaryTableBulkWriter.BatchSize</c> so that the streaming
    /// reader is exercised across several bulk copy batches.
    /// </summary>
    private const int ManyRowsCount = 25000;

    protected override void CheckRequirements() =>
      Require.AllFeaturesSupported(ProviderFeatures.BulkCopyTemporaryTables);

    protected override DomainConfiguration BuildConfiguration()
    {
      var configuration = DomainConfigurationFactory.Create();
      configuration.Types.Register(typeof(BulkCopyEntity));
      configuration.UpgradeMode = DomainUpgradeMode.Recreate;
      return configuration;
    }

    protected override void PopulateData()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();
      _ = new BulkCopyEntity(session, 1);
      tx.Complete();
    }

    [Test]
    public void BulkCopyFeatureIsReportedTest()
    {
      Assert.That(StorageProviderInfo.Instance.CheckAllFeaturesSupported(ProviderFeatures.BulkCopyTemporaryTables));
    }

    /// <summary>
    /// A bulk load goes straight to the storage, bypassing the command processor, so no
    /// <c>INSERT</c> statement for the temporary table may be emitted at all.
    /// </summary>
    [Test]
    public void NoInsertStatementsAreEmittedTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var commands = new List<string>();
      session.Events.DbCommandExecuting += (_, args) => commands.Add(args.Command.CommandText);

      using (var stored = session.Query.StoreInTempTable(GetRowDtos(10))) {
        _ = stored.Count();
      }

      Assert.That(commands.Count(InsertsIntoTemporaryTable), Is.EqualTo(0));
      Assert.That(commands.Count(CreatesTemporaryTable), Is.EqualTo(1));
      Assert.That(commands.Count(DropsTemporaryTable), Is.EqualTo(1));

      tx.Complete();
    }

    /// <summary>
    /// Every conversion the batched <c>INSERT</c> path applies must be applied by the bulk load too:
    /// <see cref="TimeSpan"/> becomes ticks times 100 in a <c>bigint</c> column, <see cref="char"/>
    /// becomes a string, unsigned integers widen, enums unwrap to their underlying type.
    /// </summary>
    /// <remarks>
    /// The values are checked with predicates rather than by materializing the items back, because
    /// <c>ExpressionMaterializer</c> cannot reconstruct a local collection item. A predicate is
    /// compiled by the ORM against the same columns, so a wrong conversion simply matches nothing.
    /// </remarks>
    [Test]
    public void AllSupportedTypesAreWrittenCorrectlyTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var dto = GetDto();
      using var stored = session.Query.StoreInTempTable(new[] { dto });

      Assert.That(stored.Count(), Is.EqualTo(1));
      Assert.Multiple(() => {
        Assert.That(stored.Count(d => d.Bool == dto.Bool), Is.EqualTo(1), nameof(AllTypesDto.Bool));
        Assert.That(stored.Count(d => d.Byte == dto.Byte), Is.EqualTo(1), nameof(AllTypesDto.Byte));
        Assert.That(stored.Count(d => d.SByte == dto.SByte), Is.EqualTo(1), nameof(AllTypesDto.SByte));
        Assert.That(stored.Count(d => d.Short == dto.Short), Is.EqualTo(1), nameof(AllTypesDto.Short));
        Assert.That(stored.Count(d => d.UShort == dto.UShort), Is.EqualTo(1), nameof(AllTypesDto.UShort));
        Assert.That(stored.Count(d => d.Int == dto.Int), Is.EqualTo(1), nameof(AllTypesDto.Int));
        Assert.That(stored.Count(d => d.UInt == dto.UInt), Is.EqualTo(1), nameof(AllTypesDto.UInt));
        Assert.That(stored.Count(d => d.Long == dto.Long), Is.EqualTo(1), nameof(AllTypesDto.Long));
        Assert.That(stored.Count(d => d.ULong == dto.ULong), Is.EqualTo(1), nameof(AllTypesDto.ULong));
        Assert.That(stored.Count(d => d.Float == dto.Float), Is.EqualTo(1), nameof(AllTypesDto.Float));
        Assert.That(stored.Count(d => d.Double == dto.Double), Is.EqualTo(1), nameof(AllTypesDto.Double));
        Assert.That(stored.Count(d => d.Decimal == dto.Decimal), Is.EqualTo(1), nameof(AllTypesDto.Decimal));
        Assert.That(stored.Count(d => d.Char == dto.Char), Is.EqualTo(1), nameof(AllTypesDto.Char));
        Assert.That(stored.Count(d => d.String == dto.String), Is.EqualTo(1), nameof(AllTypesDto.String));
        Assert.That(stored.Count(d => d.DateTime == dto.DateTime), Is.EqualTo(1), nameof(AllTypesDto.DateTime));
        Assert.That(stored.Count(d => d.DateTimeOffset == dto.DateTimeOffset), Is.EqualTo(1),
          nameof(AllTypesDto.DateTimeOffset));
        Assert.That(stored.Count(d => d.TimeOnly == dto.TimeOnly), Is.EqualTo(1), nameof(AllTypesDto.TimeOnly));
        Assert.That(stored.Count(d => d.TimeSpan == dto.TimeSpan), Is.EqualTo(1), nameof(AllTypesDto.TimeSpan));
        Assert.That(stored.Count(d => d.Guid == dto.Guid), Is.EqualTo(1), nameof(AllTypesDto.Guid));
        Assert.That(stored.Count(d => d.Enum == dto.Enum), Is.EqualTo(1), nameof(AllTypesDto.Enum));
      });

      tx.Complete();
    }

    /// <summary>
    /// The legacy deferred <see cref="QueryEndpoint.Store{TElement}"/> shares the same fill path,
    /// so it is bulk loaded as well.
    /// </summary>
    [Test]
    public void DeferredStoreIsBulkLoadedTooTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var commands = new List<string>();
      session.Events.DbCommandExecuting += (_, args) => commands.Add(args.Command.CommandText);

      var dtos = GetRowDtos(10);
      Assert.That(session.Query.Store(dtos).Count(), Is.EqualTo(10));
      Assert.That(commands.Count(InsertsIntoTemporaryTable), Is.EqualTo(0));

      tx.Complete();
    }

    [Test]
    public void ManyRowsTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var commands = new List<string>();
      session.Events.DbCommandExecuting += (_, args) => commands.Add(args.Command.CommandText);

      using var stored = session.Query.StoreInTempTable(GetRowDtos(ManyRowsCount));

      Assert.That(commands.Count(InsertsIntoTemporaryTable), Is.EqualTo(0));
      Assert.That(stored.Count(), Is.EqualTo(ManyRowsCount));
      Assert.That(stored.Count(d => d.Id == ManyRowsCount - 1), Is.EqualTo(1));
      Assert.That(stored.Count(d => d.Name == "row-12345"), Is.EqualTo(1));
      Assert.That(stored.Max(d => d.Id), Is.EqualTo(ManyRowsCount - 1));

      tx.Complete();
    }

    private static AllTypesDto GetDto() =>
      new() {
        Bool = true,
        Byte = byte.MaxValue,
        SByte = sbyte.MinValue,
        Short = short.MinValue,
        UShort = ushort.MaxValue,
        Int = int.MinValue,
        UInt = uint.MaxValue,
        Long = long.MinValue,
        ULong = ulong.MaxValue,
        Float = 1.5f,
        Double = -2.25d,
        Decimal = 12345.6789m,
        Char = 'A',
        String = "bulk copy",
        DateTime = new DateTime(2024, 5, 17, 13, 45, 30, DateTimeKind.Unspecified).AddTicks(1234567),
        DateTimeOffset = new DateTimeOffset(2024, 5, 17, 13, 45, 30, TimeSpan.FromHours(3)),
        // 13:45:30.1234567, built from ticks so that it keeps sub-millisecond precision.
        TimeOnly = TimeOnly.FromTimeSpan(TimeSpan.FromTicks(495301234567)),
        TimeSpan = TimeSpan.FromTicks(1234567890123),
        Guid = new Guid("8f14e45f-ceea-467a-9f1b-2f0d7c1a5b64"),
        Bytes = new byte[] { 0, 1, 127, 255 },
        Enum = SampleEnum.Two,
      };

    private static List<RowDto> GetRowDtos(int count) =>
      Enumerable.Range(0, count).Select(i => new RowDto { Id = i, Name = $"row-{i}" }).ToList();

    private static bool InsertsIntoTemporaryTable(string commandText) =>
      Contains(commandText, "INSERT") && Contains(commandText, "tmp_");

    private static bool CreatesTemporaryTable(string commandText) =>
      Contains(commandText, "CREATE") && Contains(commandText, "tmp_");

    private static bool DropsTemporaryTable(string commandText) =>
      Contains(commandText, "DROP") && Contains(commandText, "tmp_");

    private static bool Contains(string commandText, string fragment) =>
      commandText.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0;
  }
}
