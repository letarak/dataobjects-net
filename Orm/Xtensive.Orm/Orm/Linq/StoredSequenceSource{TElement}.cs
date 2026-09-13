// Copyright (C) 2024 Xtensive LLC.
// This code is distributed under MIT license terms.
// See the License.txt file in the project root for more information.

using System;
using System.Collections;
using System.Collections.Generic;

namespace Xtensive.Orm.Linq
{
  /// <summary>
  /// Marks a constant that carries a <see cref="StoredSequenceHandle"/> inside an expression tree.
  /// </summary>
  internal interface IStoredSequenceSource
  {
    /// <summary>
    /// Gets the handle of the temporary table the sequence was materialized into.
    /// </summary>
    StoredSequenceHandle Handle { get; }
  }

  /// <summary>
  /// The expression tree placeholder for an already materialized stored sequence.
  /// </summary>
  /// <remarks>
  /// <see cref="StoredSequence{TElement}"/> builds its expression as
  /// <c>Queryable.AsQueryable(Constant(StoredSequenceSource))</c>, mirroring what
  /// <see cref="QueryEndpoint.Store{TElement}"/> does for a deferred local collection.
  /// The translator recognizes the constant and emits a reference to the existing temporary
  /// table instead of taking the local collection path, which would create a second table
  /// and fill it again on every enumeration.
  /// </remarks>
  internal sealed class StoredSequenceSource<TElement> : IStoredSequenceSource, IEnumerable<TElement>
  {
    /// <inheritdoc/>
    public StoredSequenceHandle Handle { get; }

    public IEnumerator<TElement> GetEnumerator() =>
      throw new InvalidOperationException(Strings.ExStoredSequenceIsAlreadyMaterialized);

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public StoredSequenceSource(StoredSequenceHandle handle)
    {
      Handle = handle ?? throw new ArgumentNullException(nameof(handle));
    }
  }
}
