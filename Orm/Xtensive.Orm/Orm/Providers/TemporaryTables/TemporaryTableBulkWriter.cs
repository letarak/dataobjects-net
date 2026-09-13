// Copyright (C) 2024 Xtensive LLC.
// This code is distributed under MIT license terms.
// See the License.txt file in the project root for more information.

using System.Collections.Generic;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using Tuple = Xtensive.Tuples.Tuple;

namespace Xtensive.Orm.Providers
{
  /// <summary>
  /// Fills temporary tables with a provider native bulk load where one is available.
  /// </summary>
  /// <remarks>
  /// <para>
  /// The default implementation reports that no bulk load is available and callers fall back to the
  /// regular batched <c>INSERT</c> statements. A provider assembly shadows this handler the same way
  /// it shadows <see cref="DomainHandler"/>: a public type deriving from it, placed in the provider's
  /// handler namespace, is picked up by <see cref="HandlerFactory"/> automatically.
  /// <c>Xtensive.Orm.SqlServer</c> does so using <c>SqlBulkCopy</c>.
  /// </para>
  /// <para>
  /// A <see langword="false"/> result from <see cref="CanStore"/> or <see cref="TryStore"/> must mean
  /// "bulk load is not applicable and nothing has been written", so that the caller can safely fall
  /// back to <c>INSERT</c>. Once a bulk load has actually begun, failures must surface as exceptions
  /// instead, because part of the data may already be in the table.
  /// </para>
  /// </remarks>
  public class TemporaryTableBulkWriter : DomainBoundHandler
  {
    /// <summary>
    /// Gets a value indicating whether this storage can bulk load temporary tables at all.
    /// </summary>
    public virtual bool IsSupported => false;

    /// <summary>
    /// Determines whether every column of <paramref name="descriptor"/> can be bulk loaded.
    /// </summary>
    /// <param name="descriptor">The descriptor of the temporary table that is about to be filled.</param>
    /// <returns>
    /// <see langword="true"/> if a subsequent <see cref="TryStore"/> call for this descriptor
    /// can be expected to succeed; otherwise <see langword="false"/>.
    /// </returns>
    /// <remarks>
    /// Called before anything is written and must not enumerate the data, so that rejecting a
    /// descriptor leaves the caller free to fall back to <c>INSERT</c> statements.
    /// </remarks>
    public virtual bool CanStore(TemporaryTableDescriptor descriptor) => false;

    /// <summary>
    /// Loads <paramref name="tuples"/> into the temporary table described by <paramref name="descriptor"/>.
    /// </summary>
    /// <param name="connection">The open connection the temporary table was created on.</param>
    /// <param name="transaction">The transaction the connection is currently in, if any.</param>
    /// <param name="descriptor">The descriptor of the already created temporary table.</param>
    /// <param name="tuples">The rows to load.</param>
    /// <returns>
    /// <see langword="true"/> if the rows were loaded; <see langword="false"/> if bulk load turned out
    /// to be inapplicable and nothing was written, in which case the caller falls back to <c>INSERT</c>.
    /// </returns>
    public virtual bool TryStore(DbConnection connection, DbTransaction transaction,
      TemporaryTableDescriptor descriptor, IEnumerable<Tuple> tuples) => false;

    /// <inheritdoc cref="TryStore"/>
    public virtual Task<bool> TryStoreAsync(DbConnection connection, DbTransaction transaction,
      TemporaryTableDescriptor descriptor, IEnumerable<Tuple> tuples, CancellationToken token) =>
      Task.FromResult(false);
  }
}
