using Glazor.EntityFrameworkCore;

namespace Glazor.Tests;

/// <summary><see cref="WordSort"/> orders texts as SQL Server's <c>Latin1_General_CI_AS</c> does; the orders are read from it.</summary>
public class WordSortTests
{
    private static readonly IComparer<object> comparer =
        WordSort.Comparer(Comparer<object>.Create((x, y) => string.Compare((string)x, (string)y, StringComparison.InvariantCulture)));

    [TestCase("ab", "'ab", "'a'b", "'a'b'", "'ab'", "-ab", "-a'b", "-a'b-", "-a-b", "-a-b-", "-ab-", "a'b", "a'b'", "a'b-", "a-b", "a-b-", "ab'", "ab-")]
    [TestCase("coop", "co'op", "co-op", "co\u2010op", "co\u2011op", "co\u2012op", "co\u2013op", "co\u2014op", "co\u2015op", "coopa")]
    [TestCase("coa", "coop", "'coop", "co-op", "cop")]
    [TestCase("dallara", "dangelo", "d'angelo", "dante", "dell'acqua", "dellera", "de-luca")]
    public void MarksOnlyOrderTextsEqualWithoutThemTest(params string[] ordered)
    {
        Assert.Multiple(() =>
        {
            for (int i = 0; i < ordered.Length; i++)
                for (int j = 0; j < ordered.Length; j++)
                    Assert.That(Math.Sign(comparer.Compare(ordered[i], ordered[j])), Is.EqualTo(i.CompareTo(j)), $"{ordered[i]} against {ordered[j]}");
        });
    }
}
