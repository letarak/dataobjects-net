// Copyright (C) 2024 Xtensive LLC.
// This code is distributed under MIT license terms.
// See the License.txt file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Xtensive.Core;
using Xtensive.Orm.Configuration;
using Xtensive.Orm.Linq;
using Xtensive.Orm.Providers;
using Xtensive.Orm.Tests.Linq.StoredSequenceTestModel;

namespace Xtensive.Orm.Tests.Linq.StoredSequenceTestModel
{
  [HierarchyRoot]
  [KeyGenerator(KeyGeneratorKind.None)]
  public sealed class StoredItem : Entity
  {
    [Field, Key]
    public int Id { get; private set; }

    [Field(Length = 50)]
    public string Name { get; private set; }

    public StoredItem(Session session, int id)
      : base(session, id)
    {
      Name = "Item" + id;
    }
  }

  public sealed class ItemDto
  {
    public int Id { get; set; }

    public string Name { get; set; }
  }
}

namespace Xtensive.Orm.Tests.Linq
{
  [TestFixture]
  public class StoredSequenceTest : AutoBuildTest
  {
    private const string TempTableNameMarker = "tmp_";

    protected override void CheckRequirements() =>
      Require.AllFeaturesSupported(ProviderFeatures.TemporaryTables);

    protected override DomainConfiguration BuildConfiguration()
    {
      var configuration = DomainConfigurationFactory.Create();
      configuration.Types.Register(typeof(StoredItem));
      configuration.UpgradeMode = DomainUpgradeMode.Recreate;
      return configuration;
    }

    protected override void PopulateData()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();
      for (var id = 1; id <= 20; id++) {
        _ = new StoredItem(session, id);
      }

      tx.Complete();
    }

    [Test]
    public void RequiresActiveTransactionTest()
    {
      using var session = Domain.OpenSession();
      _ = Assert.Throws<InvalidOperationException>(() => session.Query.StoreInTempTable(GetDtos()));
    }

    [Test]
    public void MainTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var dtos = GetDtos(session);
      using var stored = session.Query.StoreInTempTable(dtos);

      var result = session.Query.All<StoredItem>()
        .Join(stored, item => item.Id, dto => dto.Id, (item, dto) => new { item.Id, dto.Name })
        .ToList();

      Assert.That(result.Count, Is.EqualTo(dtos.Count));
      Assert.That(result.Select(pair => pair.Id), Is.EquivalentTo(dtos.Select(dto => dto.Id)));
      Assert.That(result.Select(pair => pair.Name), Is.EquivalentTo(dtos.Select(dto => dto.Name)));

      tx.Complete();
    }

    [Test]
    public async Task MainAsyncTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var dtos = GetDtos(session);
      var stored = await session.Query.StoreInTempTableAsync(dtos).ConfigureAwait(false);
      await using (stored) {
        var result = (await session.Query.All<StoredItem>()
          .Join(stored, item => item.Id, dto => dto.Id, (item, dto) => new { item.Id, dto.Name })
          .ExecuteAsync().ConfigureAwait(false)).ToList();

        Assert.That(result.Count, Is.EqualTo(dtos.Count));
        Assert.That(result.Select(pair => pair.Id), Is.EquivalentTo(dtos.Select(dto => dto.Id)));
      }

      tx.Complete();
    }

    /// <summary>
    /// The whole point of the eager table: it is created once when the handle is created,
    /// dropped once when the handle is disposed, and querying it - even several times and even
    /// with several references inside a single query - emits no table lifecycle statements.
    /// </summary>
    [Test]
    public void SingleTableForAnyNumberOfUsagesTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var commands = new List<string>();
      session.Events.DbCommandExecuting += (_, args) => commands.Add(args.Command.CommandText);

      var dtos = GetDtos(session);
      using (var stored = session.Query.StoreInTempTable(dtos)) {
        Assert.That(CountCreates(commands), Is.EqualTo(1), "Table must be created once, by StoreInTempTable");
        Assert.That(CountDrops(commands), Is.EqualTo(0));

        commands.Clear();

        // Two references to the same stored sequence within one query.
        var selfJoin = stored
          .Join(stored, left => left.Id, right => right.Id, (left, _) => left.Id)
          .ToList();
        Assert.That(selfJoin.Count, Is.EqualTo(dtos.Count));

        // And the same sequence queried again afterwards.
        _ = stored.Select(dto => dto.Name).ToList();
        _ = stored.Count();

        Assert.That(CountCreates(commands), Is.EqualTo(0), "Querying must not create the table again");
        Assert.That(CountDrops(commands), Is.EqualTo(0), "Querying must not drop the table");
        Assert.That(CountInserts(commands), Is.EqualTo(0), "Querying must not populate the table again");
      }

      Assert.That(CountDrops(commands), Is.EqualTo(1), "Table must be dropped once, by Dispose");

      tx.Complete();
    }

    /// <summary>
    /// The same scenario with <see cref="QueryEndpoint.Store{TElement}"/>, which recreates
    /// the table for every usage. Documents the difference the new method removes.
    /// </summary>
    [Test]
    public void DeferredStoreRecreatesTablePerUsageTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var commands = new List<string>();
      session.Events.DbCommandExecuting += (_, args) => commands.Add(args.Command.CommandText);

      var dtos = GetDtos(session);
      var stored = session.Query.Store(dtos);

      _ = stored.Join(stored, left => left.Id, right => right.Id, (left, _) => left.Id).ToList();

      Assert.That(CountCreates(commands), Is.GreaterThan(1));

      tx.Complete();
    }

    [Test]
    public void ProjectionAndOrderingTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var dtos = GetDtos(session);
      using var stored = session.Query.StoreInTempTable(dtos);

      var names = stored.Select(dto => dto.Name).OrderBy(name => name).ToList();

      Assert.That(names, Is.EqualTo(dtos.Select(dto => dto.Name).OrderBy(name => name)));

      tx.Complete();
    }

    [Test]
    public void GroupingTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var dtos = GetDtos(session);
      using var stored = session.Query.StoreInTempTable(dtos);

      var grouped = stored
        .GroupBy(dto => dto.Id % 2)
        .Select(group => new { group.Key, Count = group.Count(), Sum = group.Sum(dto => dto.Id) })
        .ToList();

      var expected = dtos
        .GroupBy(dto => dto.Id % 2)
        .Select(group => new { group.Key, Count = group.Count(), Sum = group.Sum(dto => dto.Id) });

      Assert.That(grouped.Count, Is.EqualTo(2));
      Assert.That(grouped.Select(x => x.Key), Is.EquivalentTo(expected.Select(x => x.Key)));
      Assert.That(grouped.Select(x => x.Count), Is.EquivalentTo(expected.Select(x => x.Count)));
      Assert.That(grouped.Select(x => x.Sum), Is.EquivalentTo(expected.Select(x => x.Sum)));

      tx.Complete();
    }

    [Test]
    public void AggregateTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var dtos = GetDtos(session);
      using var stored = session.Query.StoreInTempTable(dtos);

      Assert.That(stored.Count(), Is.EqualTo(dtos.Count));
      Assert.That(stored.Max(dto => dto.Id), Is.EqualTo(dtos.Max(dto => dto.Id)));
      Assert.That(stored.Sum(dto => dto.Id), Is.EqualTo(dtos.Sum(dto => dto.Id)));

      tx.Complete();
    }

    /// <summary>
    /// The stored sequence is used both as a correlated subquery source and as a scalar
    /// subquery inside a predicate over an entity query.
    /// </summary>
    [Test]
    public void CorrelatedSubqueryTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var dtos = GetDtos(session);
      using var stored = session.Query.StoreInTempTable(dtos);
      var minId = dtos.Min(dto => dto.Id);

      var matched = session.Query.All<StoredItem>()
        .Where(item => stored.Any(dto => dto.Id == item.Id))
        .Select(item => item.Id)
        .ToList();
      var greater = session.Query.All<StoredItem>()
        .Where(item => item.Id > stored.Min(dto => dto.Id))
        .Select(item => item.Id)
        .ToList();

      Assert.That(matched, Is.EquivalentTo(dtos.Select(dto => dto.Id)));
      Assert.That(greater, Is.EquivalentTo(
        session.Query.All<StoredItem>().AsEnumerable().Where(item => item.Id > minId).Select(item => item.Id)));

      tx.Complete();
    }

    [Test]
    public void DisposedHandleCannotBeUsedTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var stored = session.Query.StoreInTempTable(GetDtos(session));
      stored.Dispose();
      // Disposing twice must be harmless.
      stored.Dispose();

      AssertInvalidOperation(() => _ = stored.ToList());

      tx.Complete();
    }

    [Test]
    public void CompletedTransactionInvalidatesHandleTest()
    {
      using var session = Domain.OpenSession();
      StoredSequence<ItemDto> stored;
      using (var tx = session.OpenTransaction()) {
        stored = session.Query.StoreInTempTable(GetDtos(session));
        Assert.DoesNotThrow(() => _ = stored.Count());
        tx.Complete();
      }

      AssertInvalidOperation(() => _ = stored.Count());
      // The guard already dropped the table together with the transaction, disposal must not fail.
      Assert.DoesNotThrow(() => stored.Dispose());
    }

    [Test]
    public void SessionTableMainTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var dtos = GetDtos(session);
      var stored = session.Query.StoreInSessionTable(dtos);

      var result = session.Query.All<StoredItem>()
        .Join(stored, item => item.Id, dto => dto.Id, (item, dto) => new { item.Id, dto.Name })
        .ToList();

      Assert.That(result.Count, Is.EqualTo(dtos.Count));
      Assert.That(result.Select(pair => pair.Id), Is.EquivalentTo(dtos.Select(dto => dto.Id)));

      tx.Complete();
    }

    [Test]
    public async Task SessionTableAsyncTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var dtos = GetDtos(session);
      var stored = await session.Query.StoreInSessionTableAsync(dtos).ConfigureAwait(false);

      var result = (await stored.Select(dto => dto.Id).ExecuteAsync().ConfigureAwait(false)).ToList();

      Assert.That(result, Is.EquivalentTo(dtos.Select(dto => dto.Id)));

      tx.Complete();
    }

    /// <summary>
    /// Creating a session scoped table needs no transaction, because nothing has to be released
    /// explicitly - unlike <see cref="QueryEndpoint.StoreInTempTable{TElement}"/>, which refuses to
    /// run without one. Enumerating the resulting query does need a transaction, but that is a general
    /// DataObjects.Net requirement (<c>Session.DemandTransaction</c>) rather than a restriction here.
    /// </summary>
    [Test]
    public void SessionTableCanBeCreatedWithoutTransactionTest()
    {
      using var session = Domain.OpenSession();

      var dtos = GetDtos();
      _ = Assert.Throws<InvalidOperationException>(() => session.Query.StoreInTempTable(dtos));
      var stored = session.Query.StoreInSessionTable(dtos);

      using var tx = session.OpenTransaction();
      Assert.That(stored.Count(), Is.EqualTo(dtos.Count));
      Assert.That(stored.Select(dto => dto.Id).ToList(), Is.EquivalentTo(dtos.Select(dto => dto.Id)));
      tx.Complete();
    }

    /// <summary>
    /// Nothing is dropped by the ORM: the storage removes the table when the connection closes.
    /// </summary>
    [Test]
    public void SessionTableIsNeverDroppedTest()
    {
      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var commands = new List<string>();
      session.Events.DbCommandExecuting += (_, args) => commands.Add(args.Command.CommandText);

      var stored = session.Query.StoreInSessionTable(GetDtos(session));
      _ = stored.Count();
      _ = stored.Select(dto => dto.Name).ToList();

      Assert.That(CountCreates(commands), Is.EqualTo(1));
      Assert.That(CountDrops(commands), Is.EqualTo(0), "the storage drops the table, not the ORM");
      if (StorageProviderInfo.Instance.CheckAllFeaturesSupported(ProviderFeatures.BulkCopyTemporaryTables)) {
        Assert.That(CountInserts(commands), Is.EqualTo(0), "rows are bulk loaded, not inserted");
      }

      tx.Complete();
    }

    [Test]
    public void SessionTableIsNotValidAfterTransactionTest()
    {
      using var session = Domain.OpenSession();
      IQueryable<ItemDto> stored;
      using (var tx = session.OpenTransaction()) {
        stored = session.Query.StoreInSessionTable(GetDtos(session));
        Assert.DoesNotThrow(() => _ = stored.Count());
        tx.Complete();
      }

      AssertInvalidOperation(() => _ = stored.Count());
    }

    /// <summary>
    /// A stored sequence is resolved while the query is being translated, so the lifetime failure
    /// surfaces as a <see cref="QueryTranslationException"/> carrying the reason inside.
    /// </summary>
    private static void AssertInvalidOperation(TestDelegate action)
    {
      var exception = Assert.Throws<QueryTranslationException>(action);
      Assert.That(exception.InnerException, Is.InstanceOf<InvalidOperationException>());
    }

    private static List<ItemDto> GetDtos(Session session) =>
      session.Query.All<StoredItem>().Take(5).AsEnumerable()
        .Select(item => new ItemDto { Id = item.Id, Name = item.Name })
        .ToList();

    private static List<ItemDto> GetDtos() =>
      Enumerable.Range(1, 5).Select(id => new ItemDto { Id = id, Name = "Item" + id }).ToList();

    private static int CountCreates(IEnumerable<string> commands) =>
      commands.Count(command => Contains(command, "CREATE") && Contains(command, TempTableNameMarker));

    private static int CountDrops(IEnumerable<string> commands) =>
      commands.Count(command => Contains(command, "DROP") && Contains(command, TempTableNameMarker));

    private static int CountInserts(IEnumerable<string> commands) =>
      commands.Count(command => Contains(command, "INSERT") && Contains(command, TempTableNameMarker));

    private static bool Contains(string commandText, string fragment) =>
      commandText.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0;
  }
}
