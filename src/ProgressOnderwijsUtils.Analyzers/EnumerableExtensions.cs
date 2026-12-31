using System;
using System.Collections.Generic;

namespace ProgressOnderwijsUtils.Analyzers;

static class EnumerableExtensions
{
    public static bool None<TSource>(this IEnumerable<TSource> source, Func<TSource, bool> predicate)
    {
        foreach (var item in source) {
            if (predicate(item)) {
                return false;
            }
        }
        return true;
    }
}
