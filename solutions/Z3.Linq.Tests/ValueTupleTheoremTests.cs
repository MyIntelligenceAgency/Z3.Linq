namespace Z3.Linq.Tests;

/// <summary>
/// Tests for ValueTuple theorem environments.
///
/// `Theorem.ConstructFromModel`
/// matched constructor parameters to environment members with an ordinal name comparison.
/// A ValueTuple's fields are named Item1..ItemN (named elements x/y/z are erased to Item*
/// in reflection) while its constructor parameters are named item1..itemN, so the ordinal
/// lookup never matched and Solve threw NotSupportedException for every ValueTuple theorem --
/// including the two ValueTuple sections of the shipped Z3.Linq.Demo, which crashed mid-run.
/// The fix adds a case-insensitive fallback index used only when the ordinal lookup misses.
/// (Finding 1, MyIntelligenceAgency/Z3.Linq#35; measured at CoursIA #18770.)
/// </summary>
[TestClass]
public class ValueTupleTheoremTests
{
    /// <summary>Named tuple (bool x, bool y) materialises from the model.</summary>
    /// <remarks>
    /// Reflection binds fields Item1/Item2 while the ValueTuple`2 constructor takes
    /// item1/item2. Before the fix this was the NotSupportedException from the demo's
    /// "t.x ^ t.y using ValueTuples" section.
    /// </remarks>
    [TestMethod]
    public void ValueTuple_Pair_IsConstructedFromModel()
    {
        using var ctx = new Z3Context();
        var result = ctx.NewTheorem<(bool x, bool y)>()
            .Where(t => t.x ^ t.y)
            .Solve();

        Assert.IsTrue(result.x ^ result.y);
    }

    /// <summary>The demo's Bart De Smet TechEd 2012 example: x - y in [1,3], x = 2z + y.</summary>
    [TestMethod]
    public void ValueTuple_Triple_SatisfiesAllConstraints()
    {
        using var ctx = new Z3Context();
        var result = ctx.NewTheorem<(int x, int y, int z)>()
            .Where(t => t.x - t.y >= 1)
            .Where(t => t.x - t.y <= 3)
            .Where(t => t.x == 2 * t.z + t.y)
            .Solve();

        Assert.IsTrue(result.x - result.y >= 1 && result.x - result.y <= 3);
        Assert.AreEqual(result.x, 2 * result.z + result.y);
    }

    /// <summary>A positional tuple (exact ordinal match) keeps materializing identically.</summary>
    /// <remarks>
    /// Regression guard for the fallback: if the case-insensitive index took precedence,
    /// members differing only by case could mis-bind.
    /// </remarks>
    [TestMethod]
    public void ValueTuple_StillPrefersOrdinalMatch_ForRecordEnvironments()
    {
        using var ctx = new Z3Context();
        var result = ctx.NewTheorem<(int a, int b)>()
            .Where(t => t.a + t.b == 10)
            .Where(t => t.a == 4)
            .Solve();

        Assert.AreEqual(4, result.a);
        Assert.AreEqual(6, result.b);
    }
}
