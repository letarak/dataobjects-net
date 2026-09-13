// Copyright (C) 2024 Xtensive LLC.
// This code is distributed under MIT license terms.
// See the License.txt file in the project root for more information.

using System.Linq;
using NUnit.Framework;
using TestCommon.Model;
using Xtensive.Orm.Providers;

namespace Xtensive.Orm.BulkOperations.Tests
{
  /// <summary>
  /// Bulk statements are a single SQL command, so a sequence stored with
  /// <see cref="QueryEndpoint.Store{TElement}"/> cannot be used with them: its temporary table
  /// is only created while the query is being enumerated, which never happens here.
  /// <see cref="QueryEndpoint.StoreInTempTable{TElement}"/> creates the table up front,
  /// so the bulk statement can reference it directly.
  /// </summary>
  [TestFixture]
  internal class StoredSequenceBulkTest : BulkOperationBaseTest
  {
    [Test]
    public void UpdateUsingStoredSequenceTest()
    {
      Xtensive.Orm.Tests.Require.AllFeaturesSupported(ProviderFeatures.TemporaryTables);

      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var bar1 = new Bar(session) { Name = "one" };
      var bar2 = new Bar(session) { Name = "two" };
      var bar3 = new Bar(session) { Name = "three" };
      var ids = new[] { bar1.Id, bar3.Id };

      using (var stored = session.Query.StoreInTempTable(ids)) {
        var updated = session.Query.All<Bar>()
          .Where(bar => stored.Any(id => id == bar.Id))
          .Set(bar => bar.Name, "updated")
          .Update();

        Assert.That(updated, Is.EqualTo(2));
      }

      Assert.That(bar1.Name, Is.EqualTo("updated"));
      Assert.That(bar2.Name, Is.EqualTo("two"));
      Assert.That(bar3.Name, Is.EqualTo("updated"));

      tx.Complete();
    }

    [Test]
    public void DeleteUsingStoredSequenceTest()
    {
      Xtensive.Orm.Tests.Require.AllFeaturesSupported(ProviderFeatures.TemporaryTables);

      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var bar1 = new Bar(session) { Name = "one" };
      var bar2 = new Bar(session) { Name = "two" };
      var bar3 = new Bar(session) { Name = "three" };
      var ids = new[] { bar1.Id, bar3.Id };

      using (var stored = session.Query.StoreInTempTable(ids)) {
        var deleted = session.Query.All<Bar>()
          .Where(bar => stored.Any(id => id == bar.Id))
          .Delete();

        Assert.That(deleted, Is.EqualTo(2));
      }

      Assert.That(session.Query.All<Bar>().Select(bar => bar.Name).ToList(), Is.EqualTo(new[] { "two" }));

      tx.Complete();
    }

    [Test]
    public void StoredSequenceIsReusedBySeveralBulkStatementsTest()
    {
      Xtensive.Orm.Tests.Require.AllFeaturesSupported(ProviderFeatures.TemporaryTables);

      using var session = Domain.OpenSession();
      using var tx = session.OpenTransaction();

      var bar1 = new Bar(session) { Name = "one", Count = 1 };
      var bar2 = new Bar(session) { Name = "two", Count = 2 };
      var bar3 = new Bar(session) { Name = "three", Count = 3 };
      var ids = new[] { bar1.Id, bar3.Id };

      using (var stored = session.Query.StoreInTempTable(ids)) {
        // The very thing the deferred Store could not do: one table, many statements.
        _ = session.Query.All<Bar>()
          .Where(bar => stored.Any(id => id == bar.Id))
          .Set(bar => bar.Name, "renamed")
          .Update();

        _ = session.Query.All<Bar>()
          .Where(bar => stored.Any(id => id == bar.Id))
          .Set(bar => bar.Count, 100)
          .Update();

        var left = session.Query.All<Bar>().Select(bar => bar.Count).ToList();
        Assert.That(session.Query.All<Bar>().Where(bar => bar.Name == "renamed").Count(), Is.EqualTo(2));
        Assert.That(left, Is.EquivalentTo(new[] { 100, 2, 100 }));
      }

      tx.Complete();
    }
  }
}
