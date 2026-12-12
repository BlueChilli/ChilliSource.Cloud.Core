using Humanizer;
using System;

namespace ChilliSource.Cloud.Core;

/// <summary>
/// String helpers built on Humanizer.
/// </summary>
public static class HumanizeExtensions
{
    /// <summary>
    /// Returns the plural form of a word if count is not 1.
    /// </summary>
    /// <param name="s">Word to pluralise.</param>
    /// <param name="count">Number of items that represent word.</param>
    /// <param name="outputCount">True to return the word prefixed with count, e.g. "3 items".</param>
    /// <returns>A string value in plural format.</returns>
    public static string ToPlural(this string s, int count = 0, bool outputCount = true)
    {
        if (count != 1)
            s = s.Pluralize();
        return outputCount ? String.Format("{0} {1}", count, s) : s;
    }
}
