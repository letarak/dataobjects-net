// Copyright (C) 2003-2010 Xtensive LLC.
// All rights reserved.
// For conditions of distribution and use, see license.
// Created by: Dmitri Maximov
// Created:    2008.09.05

using System;
using Xtensive.Core;

namespace Xtensive.Orm.Rse.Providers
{
  /// <summary>
  /// Provides access to some previously stored named <see cref="Provider"/>
  /// or stores the specified <see cref="Source"/> with the specified <see cref="Name"/>.
  /// </summary>
  /// <remarks>
  /// When <see cref="IsExternalStorage"/> is <see langword="true"/> the named storage is created and
  /// filled outside of query execution, so compiling this provider must only read from it and must
  /// not acquire, populate or clear it. <see cref="Source"/> is still present in that case, because
  /// the record set pipeline relies on it to prune and remap columns.
  /// This is how <see cref="Xtensive.Orm.Linq.StoredSequence{TElement}"/> is represented.
  /// </remarks>
  [Serializable]
  public sealed class StoreProvider : CompilableProvider
  {
    private readonly RecordSetHeader header;

    /// <summary>
    /// Gets the name of saved data.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Source provider, or <see langword="null"/> if the data is stored externally.
    /// </summary>
    public CompilableProvider Source { get; }

    /// <summary>
    /// Gets a value indicating whether the storage behind <see cref="Name"/> is created and filled
    /// outside of query execution.
    /// </summary>
    public bool IsExternalStorage { get; }

    /// <inheritdoc/>
    protected override RecordSetHeader BuildHeader()
    {
      return header;
    }

    /// <inheritdoc/>
    protected override string ParametersToString()
    {
      return Name;
    }


    // Constructors

    /// <summary>
    /// Initializes a new instance of this class.
    /// </summary>
    /// <param name="header">The <see cref="Provider.Header"/> property value.</param>
    /// <param name="name">The <see cref="Name"/> property value.</param>
    public StoreProvider(RecordSetHeader header, string name)
      : base (ProviderType.Store)
    {
      ArgumentValidator.EnsureArgumentNotNull(header, "header");
      ArgumentValidator.EnsureArgumentNotNullOrEmpty(name, "name");

      Name = name;

      this.header = header;

      Initialize();
    }

    /// <summary>
    ///   Initializes a new instance of this class.
    /// </summary>
    /// <param name="source">The <see cref="Source"/> property value.</param>
    /// <param name="name">The <see cref="Name"/> property value.</param>
    public StoreProvider(CompilableProvider source, string name)
      : this(source, name, false)
    {
    }

    /// <summary>
    /// Initializes a new instance of this class.
    /// </summary>
    /// <param name="source">The <see cref="Source"/> property value.</param>
    /// <param name="name">The <see cref="Name"/> property value.</param>
    /// <param name="isExternalStorage">The <see cref="IsExternalStorage"/> property value.</param>
    public StoreProvider(CompilableProvider source, string name, bool isExternalStorage)
      : base(ProviderType.Store, source)
    {
      ArgumentValidator.EnsureArgumentNotNull(source, "source");
      ArgumentValidator.EnsureArgumentNotNullOrEmpty(name, "name");

      Name = name;
      Source = source;
      IsExternalStorage = isExternalStorage;

      header = source.Header;

      Initialize();
    }

    /// <summary>
    /// Initializes a new instance of this class.
    /// </summary>
    /// <param name="source">The <see cref="Source"/> property value.</param>
    public StoreProvider(CompilableProvider source)
      : base(ProviderType.Store, source)
    {
      ArgumentValidator.EnsureArgumentNotNull(source, "source");

      Name = Guid.NewGuid().ToString();
      Source = source;

      header = source.Header;

      Initialize();
    }
  }
}