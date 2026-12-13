namespace Z3.Linq.Tests;

/// <summary>
/// Coverage for ValueTuple theorem environments.
///
/// A ValueTuple's members are named Item1..ItemN (the named elements x/y/z are erased in
/// reflection) while its constructor takes item1..itemN, so a name comparison that is not
/// case-insensitive never matches. The fork proposed a case-insensitive fallback index in
/// `Theorem.ConstructFromModel` for that (MyIntelligenceAgency/Z3.Linq#35, measured at
/// CoursIA #18770).
///
/// The G4 measurement of 2026-12-13 settles it the other way: on the merged line (75f63a7b,
/// which carries endjin 964f177) these three tests pass *without* that hunk -- 474 tests, 0
/// failures, 0 skipped, against 471 before this file was added. The upstream line already
/// materialises a ValueTuple environment, so the fork hunk is superseded and is dropped; what
/// stays here is the coverage.
/// </summary>
[TestClass]
public class ValueTupleTheoremTests
{
    /// <summary>Named tuple (bool x, bool y) materialises from the model.</summary>
    /// <remarks>
    /// The demo's "t.x ^ t.y using ValueTuples" section: the two members carry different
    /// values, and the solution hands them back.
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

    /// <summary>A positional tuple keeps materializing the way the ordinal lookup does it.</summary>
    /// <remarks>
    /// The member the theorem pinned takes the pinned value; the other one takes the value the
    /// model chose for it.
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
