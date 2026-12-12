using System;
using System.Collections.Generic;

namespace ChilliSource.Cloud.Core;

/// <summary>
/// Extension methods for <see cref="PagedList{T}"/>.
/// </summary>
public static class PagedListExtensions
{
    /// <summary>
    /// Wraps already paged and post-processed rows in a PagedList that keeps the paging counts of the source page,
    /// e.g. after paging in the database and then mapping or enriching the page in memory.
    /// </summary>
    /// <param name="list">The rows of the page, after post-processing.</param>
    /// <param name="pagedList">The page the rows were built from.</param>
    public static PagedList<T> ToPagedList<T, T2>(this IEnumerable<T> list, PagedList<T2> pagedList)
    {
        if (list == null) throw new ArgumentNullException(nameof(list));
        if (pagedList == null) throw new ArgumentNullException(nameof(pagedList));

        var result = PagedList<T>.CreateFrom(pagedList);
        result.AddRange(list);
        return result;
    }
}
