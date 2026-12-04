namespace Z3.Linq.Tests;

/// <summary>
/// Tests for anonymous-type theorem environments with scalar members beyond bool/int.
///
/// The anonymous-type branch of <c>Theorem.GetSolution</c> used to materialize members through an
/// inline bool/int-only dispatch, so an anonymous environment holding a <c>double</c> (or
/// string/decimal/DateTime) member threw NotSupportedException at Solve time - a gap the shipped
/// demo never exercises (its oil/warehouse problems use ValueTuple environments), so it is
/// covered here by tests. The branch now delegates scalar materialization to
/// <c>ConvertZ3Expression</c>'s full type dispatch, which already served the "onymous" branch.
/// (Finding 2, MyIntelligenceAgency/Z3.Linq#35; measured at CoursIA #18770.)
/// </summary>
[TestClass]
public class AnonymousScalarTheoryTests
{
    [TestMethod]
    public void AnonymousType_DoubleMembers_AreReadBack()
    {
        // The demo's oil/warehouse problems express this arithmetic with ValueTuple
        // environments (covered by the separate ValueTuple fix); the same shape with an
        // anonymous environment used to throw NotSupportedException at Solve time.
        using var ctx = new Z3Context();
        var result = ctx.NewTheorem(new { price = default(double), shipping = default(double) })
            .Where(t => t.price + t.shipping == 10.5)
            .Where(t => t.price == 2 * t.shipping)
            .Solve()!;

        // price = 7, shipping = 3.5 exactly (rational arithmetic, not FP).
        Assert.AreEqual(7.0, result.price, 1e-9);
        Assert.AreEqual(3.5, result.shipping, 1e-9);
    }

    [TestMethod]
    public void AnonymousType_MixedBoolIntDouble_AllMembersSurviveRoundTrip()
    {
        // Regression guard: the former inline dispatch covered bool and int; the move to
        // the shared dispatch must not regress them while adding double.
        using var ctx = new Z3Context();
        var result = ctx.NewTheorem(new { flag = default(bool), count = default(int), ratio = default(double) })
            .Where(t => t.flag)
            .Where(t => t.count > 3 && t.count < 6)
            .Where(t => t.ratio == 0.5 * t.count)
            .Solve()!;

        Assert.IsTrue(result.flag);
        Assert.IsTrue(result.count is >= 4 and <= 5, $"expected count in [4, 5], got {result.count}");
        Assert.AreEqual(0.5 * result.count, result.ratio, 1e-9);
    }
}
