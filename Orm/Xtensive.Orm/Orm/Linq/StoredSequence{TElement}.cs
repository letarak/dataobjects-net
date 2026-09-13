// Copyright (C) 2024 Xtensive LLC.
// This code is distributed under MIT license terms.
// See the License.txt file in the project root for more information.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Threading;
using System.Threading.Tasks;

namespace Xtensive.Orm.Linq
{
  /// <summary>
  /// A query over a sequence that has already been materialized into a temporary table.
  /// </summary>
  /// <typeparam name="TElement">The type of the sequence element.</typeparam>
  /// <remarks>
  /// <para>
  /// Instances are created by <see cref="QueryEndpoint.StoreInTempTable{TElement}(IEnumerable{TElement})"/>.
  /// The temporary table is created and filled when the method is called, not when a query is executed,
  /// and it is dropped when this instance is disposed. Translating a query that uses it produces
  /// a plain reference to the table, with no create, populate or cleanup statements around it.
  /// </para>
  /// <para>
  /// Because a temporary table belongs to the connection it was created on, an active transaction
  /// is required while the instance is alive. It becomes unusable once that transaction is completed,
  /// so always dispose it before committing or rolling back — a <c>using</c> block inside the
  /// transaction scope does exactly that.
  /// </para>
  /// <para>
  /// Unlike <see cref="QueryEndpoint.Store{TElement}"/>, using the same instance several times
  /// within one query or across several queries reuses a single table instead of recreating it.
  /// </para>
  /// </remarks>
  public sealed class StoredSequence<TElement> : IOrderedQueryable<TElement>, IAsyncEnumerable<TElement>,
    IDisposable, IAsyncDisposable
  {
    private readonly StoredSequenceHandle handle;
    private readonly IQueryable<TElement> query;
    private readonly IAsyncEnumerable<TElement> asyncQuery;

    /// <inheritdoc/>
    public Expression Expression => query.Expression;

    /// <inheritdoc/>
    public Type ElementType => query.ElementType;

    /// <inheritdoc/>
    public IQueryProvider Provider => query.Provider;

    /// <inheritdoc/>
    public IEnumerator<TElement> GetEnumerator() => query.GetEnumerator();

    /// <inheritdoc/>
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <inheritdoc/>
    public IAsyncEnumerator<TElement> GetAsyncEnumerator(CancellationToken cancellationToken = default) =>
      asyncQuery != null
        ? asyncQuery.GetAsyncEnumerator(cancellationToken)
        : throw new NotSupportedException();

    /// <summary>
    /// Drops the temporary table holding the sequence.
    /// Calling this method more than once has no effect.
    /// </summary>
    public void Dispose() => handle.Dispose();

    /// <summary>
    /// Asynchronously drops the temporary table holding the sequence.
    /// Calling this method more than once has no effect.
    /// </summary>
    public ValueTask DisposeAsync() => handle.DisposeAsync();

    /// <inheritdoc/>
    public override string ToString() => query.ToString();

    // Constructors

    internal StoredSequence(StoredSequenceHandle handle, IQueryable<TElement> query)
    {
      this.handle = handle;
      this.query = query;
      asyncQuery = query as IAsyncEnumerable<TElement>;
    }
  }
}
