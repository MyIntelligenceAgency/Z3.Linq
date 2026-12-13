namespace Z3.Linq;
 
using Microsoft.Z3;

using MiaPlaza.ExpressionUtils;
using MiaPlaza.ExpressionUtils.Evaluating;

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq;
using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;

/// <summary>
/// Representation of a theorem with its constraints.
/// </summary>
public class Theorem
{
    /// <summary>
    /// Theorem constraints.
    /// </summary>
    private readonly IEnumerable<LambdaExpression> constraints;

    /// <summary>
    /// The soft (weighted MaxSAT) constraints, which a solve may leave violated at a cost.
    /// </summary>
    private readonly IEnumerable<SoftConstraint> softConstraints;

    /// <summary>
    /// A constraint the solve path may sacrifice, with the weight of that sacrifice.
    /// </summary>
    /// <param name="Constraint">The predicate, which is not required to hold.</param>
    /// <param name="Weight">The penalty paid when it is left unsatisfied; strictly positive.</param>
    /// <param name="Group">The MaxSAT objective the constraint belongs to.</param>
    protected internal readonly record struct SoftConstraint(LambdaExpression Constraint, int Weight, string Group);

    /// <summary>
    /// The instance passed to <c>NewTheorem</c>, if any, whose collections give theirs a length.
    /// </summary>
    private readonly object? template;

    /// <summary>
    /// Z3 context under which the theorem is solved.
    /// </summary>
    private readonly Z3Context context;

    /// <summary>
    /// Creates a new theorem for the given Z3 context.
    /// </summary>
    /// <param name="context">Z3 context.</param>
    protected Theorem(Z3Context context)
        : this(context, [], null, [])
    {
    }

    /// <summary>
    /// Creates a new pre-constrained theorem for the given Z3 context.
    /// </summary>
    /// <param name="context">Z3 context.</param>
    /// <param name="constraints">Constraints to apply to the created theorem.</param>
    protected Theorem(Z3Context context, IEnumerable<LambdaExpression> constraints)
        : this(context, constraints, null, [])
    {
    }

    /// <summary>
    /// Creates a new pre-constrained theorem for the given Z3 context, with a template instance.
    /// </summary>
    /// <param name="context">Z3 context.</param>
    /// <param name="constraints">Constraints to apply to the created theorem.</param>
    /// <param name="template">
    /// An instance of the environment type whose collections supply a length to the solution's,
    /// or <see langword="null"/>. See #78.
    /// </param>
    protected Theorem(Z3Context context, IEnumerable<LambdaExpression> constraints, object? template)
        : this(context, constraints, template, [])
    {
    }

    /// <summary>
    /// Creates a new pre-constrained theorem for the given Z3 context, with a template instance and
    /// soft constraints.
    /// </summary>
    /// <param name="context">Z3 context.</param>
    /// <param name="constraints">Constraints to apply to the created theorem.</param>
    /// <param name="template">
    /// An instance of the environment type whose collections supply a length to the solution's,
    /// or <see langword="null"/>. See #78.
    /// </param>
    /// <param name="softConstraints">Weighted soft constraints to apply to the created theorem.</param>
    protected Theorem(Z3Context context, IEnumerable<LambdaExpression> constraints, object? template, IEnumerable<SoftConstraint> softConstraints)
    {
        this.context = context;
        this.constraints = constraints;
        this.template = template;
        this.softConstraints = softConstraints;
    }

    /// <summary>
    /// Gets the constraints of the theorem.
    /// </summary>
    protected IEnumerable<LambdaExpression> Constraints => constraints;

    /// <summary>
    /// Gets the soft constraints of the theorem.
    /// </summary>
    protected IEnumerable<SoftConstraint> SoftConstraints => softConstraints;

    /// <summary>
    /// Gets the template instance the theorem was created from, if any.
    /// </summary>
    protected object? Template => template;

    /// <summary>
    /// Gets the Z3 context under which the theorem is solved.
    /// </summary>
    protected Z3Context Context => context;

    /// <summary>
    /// Gets or sets how collection symbols in this theorem's environment are modelled in Z3.
    /// </summary>
    /// <remarks>
    /// <see cref="CollectionHandling.Array"/> (the default) gives a collection a single array
    /// constant, which Z3 reads with Select and which therefore accepts a symbolic index.
    /// <see cref="CollectionHandling.Constants"/> gives each element a constant of its own,
    /// created on first access; that is the classic binding model, and it is what a constraint
    /// that names elements individually needs. Set it on the context
    /// (<see cref="Z3Context.DefaultCollectionHandling"/>) to have every theorem of that context
    /// inherit it.
    /// </remarks>
    public CollectionHandling DefaultCollectionHandling { get; set; } = CollectionHandling.Array;

    /// <summary>
    /// Returns a comma-separated representation of the constraints embodied in the theorem.
    /// </summary>
    /// <returns>Comma-separated string representation of the theorem's constraints.</returns>
    public override string ToString()
    {
        return string.Join(", ", (from c in constraints select c.Body.ToString()).ToArray());
    }

    /// <summary>
    /// Solves the theorem using Z3.
    /// </summary>
    /// <typeparam name="T">Theorem environment type.</typeparam>
    /// <returns>Result of solving the theorem; <c>default(T)</c> if the theorem cannot be satisfied.</returns>
    /// <param name="cancellationToken">A token that interrupts the solve.</param>
    /// <remarks>
    /// For a value-type environment <c>default(T)</c> is a real, populated instance - all zeroes -
    /// and so cannot be told apart from a solution in which every symbol happens to be zero. Use
    /// <see cref="TrySolve{T}(out T, CancellationToken)"/> where that matters. See #57.
    /// </remarks>
    protected T? Solve<T>(CancellationToken cancellationToken)
    {
        return this.TrySolve<T>(out T? result, cancellationToken) ? result : default;
    }

    /// <summary>
    /// Solves the theorem and, when it is satisfiable, hands the caller a witness evaluator over the
    /// live model.
    /// </summary>
    /// <typeparam name="T">Theorem environment type.</typeparam>
    /// <param name="inspect">
    /// Callback receiving the witness evaluator. Not invoked when the theorem has no solution, and
    /// the evaluator must not be kept beyond it - the native context is disposed on return.
    /// </param>
    /// <param name="cancellationToken">A token that interrupts the solve.</param>
    /// <returns>Result of solving the theorem; <c>default(T)</c> if the theorem cannot be satisfied.</returns>
    /// <remarks>
    /// The model a solve builds is otherwise discarded once the result object is populated, so a
    /// quantity that is not itself a member of <typeparamref name="T"/> - a derived
    /// <c>t =&gt; t.X + t.Y</c>, or a relational fact - cannot be read back at all. The witness is
    /// evaluated under the same model that produced the result, so the two agree by construction.
    /// </remarks>
    protected T? Solve<T>(Action<ModelWitness<T>> inspect, CancellationToken cancellationToken)
    {
        return this.TrySolve<T>(inspect, out T? result, cancellationToken) ? result : default;
    }

    /// <summary>
    /// Solves the theorem using Z3, reporting satisfiability separately from the solution.
    /// </summary>
    /// <typeparam name="T">Theorem environment type.</typeparam>
    /// <param name="result">The solution, when the theorem could be satisfied.</param>
    /// <param name="cancellationToken">A token that interrupts the solve.</param>
    /// <returns><see langword="true"/> if the theorem was satisfiable; otherwise <see langword="false"/>.</returns>
    /// <exception cref="TheoremUndecidedException">Z3 stopped without deciding - a limit on the <see cref="Z3Context"/> was reached, or it gave up.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    protected bool TrySolve<T>([MaybeNullWhen(false)] out T result, CancellationToken cancellationToken)
    {
        return this.TrySolve<T>(null, out result, cancellationToken);
    }

    /// <summary>
    /// Solves the theorem using Z3, reporting satisfiability separately from the solution and, when
    /// it is satisfiable, handing the caller a witness evaluator over the live model.
    /// </summary>
    /// <typeparam name="T">Theorem environment type.</typeparam>
    /// <param name="inspect">
    /// Callback receiving the witness evaluator, or <see langword="null"/> to skip witness
    /// inspection. Not invoked when the theorem has no solution.
    /// </param>
    /// <param name="result">The solution, when the theorem could be satisfied.</param>
    /// <param name="cancellationToken">A token that interrupts the solve.</param>
    /// <returns><see langword="true"/> if the theorem was satisfiable; otherwise <see langword="false"/>.</returns>
    /// <exception cref="TheoremUndecidedException">Z3 stopped without deciding - a limit on the <see cref="Z3Context"/> was reached, or it gave up.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    protected bool TrySolve<T>(Action<ModelWitness<T>>? inspect, [MaybeNullWhen(false)] out T result, CancellationToken cancellationToken)
    {
        using Context ctx = this.context.CreateContext();
        var environment = GetEnvironment(ctx, typeof(T));

        // A soft constraint needs an optimizer: AssertSoft defines an implicit objective - minimise
        // the total weight left unsatisfied - that a solver has nowhere to put. A theorem without
        // any soft constraint takes the solver the context is configured to build.
        Z3Object approach = this.softConstraints.Any()
            ? ctx.MkOptimize()
            : this.context.CreateSolver(ctx);

        AssertConstraints<T>(ctx, approach, environment);

        Status status = this.Check(ctx, approach, cancellationToken);

        if (status != Status.SATISFIABLE)
        {
            result = default;
            return false;
        }

        Model model = approach switch
        {
            Solver solver => solver.Model,
            Optimize optimizer => optimizer.Model,
            _ => throw new ArgumentException("Expected a Solver or an Optimize.", nameof(approach)),
        };

        // The witness is read under the model that produced the solution, so it has to run before
        // the context goes away with this method.
        inspect?.Invoke(new ModelWitness<T>(ctx, model, environment));

        result = GetSolution<T>(ctx, model, environment, this.template);
        return true;
    }

    /// <summary>
    /// Evaluates any sub-expression over the theorem's environment under the satisfying model.
    /// </summary>
    /// <typeparam name="T">Theorem environment type.</typeparam>
    /// <remarks>
    /// Handed to the caller by <see cref="Solve{T}(Action{ModelWitness{T}}, CancellationToken)"/>
    /// while the model and its native context are still alive; it is not valid afterwards. The
    /// translation and the scalar read are exactly the ones a solution member goes through, so a
    /// witness agrees with the returned member it mirrors.
    /// </remarks>
    public sealed class ModelWitness<T>
    {
        private readonly Context context;
        private readonly Model model;
        private readonly Environment environment;

        internal ModelWitness(Context context, Model model, Environment environment)
        {
            this.context = context;
            this.model = model;
            this.environment = environment;
        }

        /// <summary>
        /// Translates a sub-expression over the theorem environment and evaluates it under the model.
        /// </summary>
        /// <typeparam name="TResult">Scalar result type, such as <c>int</c> or <c>bool</c>.</typeparam>
        /// <param name="expression">A sub-expression over the environment, such as <c>t =&gt; t.X + t.Y</c>.</param>
        /// <returns>The value of the sub-expression under the satisfying model.</returns>
        /// <remarks>
        /// The model is partial, so an expression the solver never needed an interpretation for is
        /// completed here: the witness then reports the value Z3 supplies, which is the value the
        /// corresponding member is read with too.
        /// </remarks>
        public TResult Eval<TResult>(Expression<Func<T, TResult>> expression)
        {
            // PartialEval 1.3 only accepts a lambda, so the body is folded inside a parameterless
            // one and taken back out - the same shape the visitor uses for a captured constant.
            Expression body = PartialEvaluator.PartialEval(Expression.Lambda(expression.Body), ExpressionInterpreter.Instance).Body;
            Expr handle = ExpressionVisitor.Translate(this.context, this.environment, body, expression.Parameters[0]);
            Expr value = EvaluateWithCompletion(this.model, handle);

            return (TResult)ReadZ3Value(value, Type.GetTypeCode(typeof(TResult)), "witness", null);
        }
    }

    /// <summary>
    /// Diagnoses the theorem's satisfiability without extracting a solution object.
    /// </summary>
    /// <typeparam name="T">Theorem environment type.</typeparam>
    /// <param name="cancellationToken">A token that interrupts the check.</param>
    /// <returns>
    /// The status, and on a conflict the unsatisfiable core: the hard constraints that participate
    /// in Z3's refutation, by their position in the <c>Where</c> chain.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <see cref="TrySolve{T}(out T, CancellationToken)"/> collapses every non-satisfiable outcome
    /// into <see langword="false"/>, which is the right contract for a solve and useless as a
    /// diagnostic: "your constraints contradict each other" and "Z3 ran out of budget" call for
    /// different fixes. This reports Z3's own status, including
    /// <see cref="SolveStatus.Unknown"/> rather than throwing
    /// <see cref="TheoremUndecidedException"/>.
    /// </para>
    /// <para>
    /// Each hard constraint is asserted under a fresh tracking literal, which is what lets Z3 name
    /// the ones its refutation used. The solver is therefore the general-purpose
    /// <c>Context.MkSolver()</c> and not whatever a
    /// <see cref="Z3Context"/> is configured to build: core extraction rides on hypothesis
    /// tracking, and a backend without it returns an empty or partial core - a wrong answer rather
    /// than a slow one.
    /// </para>
    /// <para>
    /// The scalar type bounds the solve path adds (see #87) are asserted here too, untracked, so
    /// that this status agrees with <see cref="TrySolve{T}(out T, CancellationToken)"/> on a
    /// theorem whose only conflict is a value outside its CLR type's range. Such a conflict still
    /// names the constraint that conflicts with the range, since removing that constraint removes
    /// the refutation.
    /// </para>
    /// </remarks>
    protected Explanation Explain<T>(CancellationToken cancellationToken)
    {
        using Context ctx = this.context.CreateContext();
        var environment = GetEnvironment(ctx, typeof(T));

        Solver solver = ctx.MkSolver();

        var constraintList = GetConstraintsToAssert<T>().ToList();
        var trackerToConstraint = new Dictionary<string, ConstraintRef>(constraintList.Count);

        for (int index = 0; index < constraintList.Count; index++)
        {
            var constraint = constraintList[index];
            BoolExpr expression = (BoolExpr)TranslateConstraint(ctx, environment, constraint);

            // The tracker carries the index so a reported core maps back to a position in the
            // Where chain; the caller never sees these names.
            string trackerName = "__track_" + index.ToString(CultureInfo.InvariantCulture);
            BoolExpr tracker = ctx.MkBoolConst(trackerName);
            trackerToConstraint[trackerName] = new ConstraintRef(index, constraint.Body.ToString());
            solver.AssertAndTrack(expression, tracker);
        }

        AssertBounds(ctx, solver, environment);

        Status status = this.CheckStatus(ctx, solver, cancellationToken);

        switch (status)
        {
            case Status.SATISFIABLE:
                return new Explanation(SolveStatus.Satisfiable, Array.Empty<ConstraintRef>());

            case Status.UNKNOWN:
                return new Explanation(SolveStatus.Unknown, Array.Empty<ConstraintRef>());

            default:
                var core = new List<ConstraintRef>();
                foreach (Expr tracker in solver.UnsatCore)
                {
                    if (trackerToConstraint.TryGetValue(tracker.ToString(), out var reference))
                    {
                        core.Add(reference);
                    }
                }

                core.Sort((left, right) => left.Index.CompareTo(right.Index));
                return new Explanation(SolveStatus.Unsatisfiable, core);
        }
    }

    /// <summary>
    /// Finds an optimal solution using Z3.
    /// </summary>
    /// <typeparam name="T">Theorem environment type.</typeparam>
    /// <typeparam name="TResult">The Theorem Result.</typeparam>
    /// <param name="direction">The optimization goal, i.e. whether to minimize or maximize the solution.</param>
    /// <param name="lambda">Expression representing the value to minimize or maximize.</param>
    /// <returns>Result of solving the theorem; <c>default(T)</c> if the theorem cannot be satisfied.</returns>
    /// <param name="cancellationToken">A token that interrupts the optimisation.</param>
    /// <remarks>
    /// Carries the same ambiguity as <see cref="Solve{T}(CancellationToken)"/> for a value-type
    /// environment. Use
    /// <see cref="TryOptimize{T, TResult}(Optimization, Expression{Func{T, TResult}}, out T, CancellationToken)"/>
    /// where that matters. See #57.
    /// </remarks>
    protected T? Optimize<T, TResult>(Optimization direction, Expression<Func<T, TResult>> lambda, CancellationToken cancellationToken)
    {
        return this.TryOptimize<T, TResult>(direction, lambda, out T? result, cancellationToken) ? result : default;
    }

    /// <summary>
    /// Finds an optimal solution using Z3, reporting satisfiability separately from the solution.
    /// </summary>
    /// <typeparam name="T">Theorem environment type.</typeparam>
    /// <typeparam name="TResult">The Theorem Result.</typeparam>
    /// <param name="direction">The optimization goal, i.e. whether to minimize or maximize the solution.</param>
    /// <param name="lambda">Expression representing the value to minimize or maximize.</param>
    /// <param name="result">The optimal solution, when the theorem could be satisfied.</param>
    /// <param name="cancellationToken">A token that interrupts the optimisation.</param>
    /// <returns><see langword="true"/> if the theorem was satisfiable; otherwise <see langword="false"/>.</returns>
    /// <exception cref="TheoremUndecidedException">Z3 stopped without deciding - a limit on the <see cref="Z3Context"/> was reached, or it gave up.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was cancelled.</exception>
    protected bool TryOptimize<T, TResult>(
        Optimization direction,
        Expression<Func<T, TResult>> lambda,
        [MaybeNullWhen(false)] out T result,
        CancellationToken cancellationToken)
    {
        using Context ctx = this.context.CreateContext();
        var environment = GetEnvironment(ctx, typeof(T));

        Optimize optimizer = ctx.MkOptimize();

        AssertConstraints<T>(ctx, optimizer, environment);

        var expression = TranslateConstraint(ctx, environment, lambda);

        switch (direction)
        {
            case Optimization.Maximize:
                optimizer.MkMaximize(expression);
                break;
            case Optimization.Minimize:
                optimizer.MkMinimize(expression);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(direction), direction, null);
        }

        Status status = this.Check(ctx, optimizer, cancellationToken);

        if (status != Status.SATISFIABLE)
        {
            result = default;
            return false;
        }

        result = GetSolution<T>(ctx, optimizer.Model, environment, this.template);
        return true;
    }

    /// <summary>
    /// Runs the check on a solver or optimizer under the limits set on the <see cref="Z3Context"/>
    /// and the caller's token, and turns an undecided outcome into an exception.
    /// </summary>
    /// <param name="ctx">The native context the check runs in.</param>
    /// <param name="approach">The <see cref="Solver"/> or <see cref="Optimize"/> to check.</param>
    /// <param name="cancellationToken">A token that interrupts the check.</param>
    /// <returns><see cref="Status.SATISFIABLE"/> or <see cref="Status.UNSATISFIABLE"/> - never <see cref="Status.UNKNOWN"/>.</returns>
    /// <remarks>
    /// <para>
    /// A cancelled token interrupts Z3 through <see cref="Context.Interrupt"/>. An interrupt that
    /// arrives before the check has started is lost - measured, not assumed - so the token is
    /// also inspected before the check, which leaves only the moment between that inspection and
    /// Z3 starting work.
    /// </para>
    /// <para>
    /// Z3 says why it stopped as a string, and the strings are not consistent: the solver says
    /// <c>timeout</c> or <c>interrupted</c>, the optimizer says <c>canceled</c> for either, and an
    /// exhausted resource limit is <c>canceled</c> on both. So cancellation is recognised from the
    /// token rather than the string, and every other <see cref="Status.UNKNOWN"/> is a
    /// <see cref="TheoremUndecidedException"/> carrying the string. Before #85 an
    /// <see cref="Status.UNKNOWN"/> was reported as unsatisfiable, which was defensible only
    /// because nothing could cause one.
    /// </para>
    /// </remarks>
    private Status Check(Context ctx, Z3Object approach, CancellationToken cancellationToken)
    {
        Status status = this.CheckStatus(ctx, approach, cancellationToken);

        if (status == Status.UNKNOWN)
        {
            cancellationToken.ThrowIfCancellationRequested();

            throw new TheoremUndecidedException(approach switch
            {
                Solver solver => solver.ReasonUnknown,
                Optimize optimizer => optimizer.ReasonUnknown,
                _ => "unknown",
            });
        }

        return status;
    }

    /// <summary>
    /// Checks the approach and returns Z3's status as it is, without turning
    /// <see cref="Status.UNKNOWN"/> into an exception.
    /// </summary>
    /// <param name="ctx">The context the approach belongs to, interrupted on cancellation.</param>
    /// <param name="approach">The <see cref="Solver"/> or <see cref="Optimize"/> to check.</param>
    /// <param name="cancellationToken">A token that interrupts the check.</param>
    /// <returns>The status Z3 reports.</returns>
    /// <remarks>
    /// The diagnostic path needs the raw status: "could not decide" is one of the outcomes it
    /// reports, not a failure of the call. Everything the two paths share - the parameters from the
    /// <see cref="Z3Context"/> (its limits and any <see cref="Z3Context.SetParameter(string, uint)"/>
    /// given), the
    /// registration of the token on
    /// <see cref="Microsoft.Z3.Context.Interrupt"/> - lives here so the two cannot drift.
    /// </remarks>
    private Status CheckStatus(Context ctx, Z3Object approach, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Disposed when this method returns, after the check has run: Params is native-backed, and
        // the solver has copied what it needs by the time Check completes. A null (nothing set) is
        // a no-op to dispose.
        using Params? parameters = this.context.CreateSolverParameters(ctx);

        switch (approach)
        {
            case Solver solver when parameters is not null:
                solver.Parameters = parameters;
                break;
            case Optimize optimizer when parameters is not null:
                optimizer.Parameters = parameters;
                break;
        }

        using (cancellationToken.Register(ctx.Interrupt))
        {
            // Read again inside the registration: the token can be cancelled between the first
            // check and the subscription, and the registration would then never fire.
            cancellationToken.ThrowIfCancellationRequested();

            return approach switch
            {
                Solver solver => solver.Check(),
                Optimize optimizer => optimizer.Check(),
                _ => throw new ArgumentException("Expected a Solver or an Optimize.", nameof(approach)),
            };
        }
    }

    /// <summary>
    /// Translates a constraint, folding the closed sub-expressions it contains first.
    /// </summary>
    /// <param name="context">Z3 context.</param>
    /// <param name="environment">Environment with bindings of theorem variables to Z3 handles.</param>
    /// <param name="constraint">The constraint to translate.</param>
    /// <returns>Z3 expression handle for the constraint.</returns>
    /// <remarks>
    /// A constraint reads captured values in shapes the visitor has no encoding for. The common
    /// one is an element of a captured collection - <c>kcal[i]</c>, or a captured lookup table -
    /// which arrives as an ArrayIndex (or a <c>get_Item</c> call) over a ConstantExpression
    /// holding the whole array; the visitor translates scalars, so the array itself reaches
    /// <c>VisitConstantValue</c> and fails there with "Unsupported constant System.Int32[]".
    /// Folding first turns the element access into the constant it denotes. Every subtree that
    /// mentions the theorem parameter stays free and is left alone by the folder, so a constraint
    /// mixing both - <c>t.X * weights[0]</c> - still reaches the visitor with its symbol intact.
    /// One shape must not be folded: a constraint built with the Z3Methods markers carries calls
    /// whose bodies throw by design - they are translated, never run - so a constraint that
    /// mentions one skips the fold entirely; the visitor folds the closed element reads of such a
    /// constraint itself. PartialEval 1.3 accepts only a LambdaExpression, so the constraint is
    /// passed as the lambda it already is and its folded Body taken back out.
    /// A host evaluation that fails does not throw out of the fold: the evaluator replaces that
    /// subtree by an exception-closure call. The artificial node no longer carries the member chain
    /// the user wrote, so it is not translated; the original constraint goes through the visitor,
    /// whose captured-member path names the null link. See ConstantMemberTests.
    /// A conversion to a mapped type is a second shape the fold must not touch: evaluated on the
    /// host, <c>(ExactReal)2.5</c> becomes a constant of the mapped type, which the visitor refuses,
    /// whereas the conversion node itself translates to the sort the mapping declares. See
    /// <c>ExpressionVisitor.MentionsMappedTypeConversion</c> and MappedTypeConversionTests.
    /// </remarks>
    private static Expr TranslateConstraint(Context context, Environment environment, LambdaExpression constraint)
    {
        Expression body = ExpressionVisitor.MentionsTranslationMarker(constraint.Body)
            || ExpressionVisitor.MentionsMappedTypeConversion(constraint.Body)
            ? constraint.Body
            : PartialEvaluator.PartialEval(constraint, ExpressionInterpreter.Instance).Body;

        if (ExpressionVisitor.MentionsExceptionClosure(body))
        {
            // A failed host fold is not translated: refusing the original constraint lets
            // VisitMember report the null link by name. ExceptionClosure.Invoke is an artificial
            // node carrying only the interpreter's exception, and erases that source expression.
            return ExpressionVisitor.Translate(context, environment, constraint.Body, constraint.Parameters[0]);
        }

        return ExpressionVisitor.Translate(context, environment, body, constraint.Parameters[0]);
    }

    /// <summary>
    /// Asserts the theorem constraints on the Z3 context.
    /// </summary>
    /// <param name="context">Z3 context.</param>
    /// <param name="approach"></param>
    /// <param name="environment">Environment with bindings of theorem variables to Z3 handles.</param>
    /// <typeparam name="T">Theorem environment type.</typeparam>
    private void AssertConstraints<T>(Context context, Z3Object approach, Environment environment)
    {
        foreach (var constraint in GetConstraintsToAssert<T>())
        {
            BoolExpr expression = (BoolExpr)TranslateConstraint(context, environment, constraint);

            Assert(approach, expression);

            this.context.LogWriteLine(expression.ToString());
        }

        AssertBounds(context, approach, environment);

        // Soft constraints: only an optimizer can carry them, each with its weight and group, so
        // that Z3 minimises the total weight of the ones it leaves unsatisfied. The solve path
        // routes through an optimizer whenever a soft constraint exists, which is the only way this
        // branch is ever reached.
        if (approach is Optimize softOptimizer)
        {
            foreach (var soft in this.softConstraints)
            {
                BoolExpr softExpression = (BoolExpr)TranslateConstraint(context, environment, soft.Constraint);

                softOptimizer.AssertSoft(softExpression, (uint)soft.Weight, soft.Group);
                this.context.LogWriteLine($"[soft w={soft.Weight} g={soft.Group}] {softExpression}");
            }
        }
    }

    /// <summary>
    /// Resolves the hard constraints to assert, applying a registered
    /// <see cref="TheoremGlobalRewriterAttribute"/> if there is one.
    /// </summary>
    /// <typeparam name="T">Theorem environment type.</typeparam>
    /// <returns>The constraints, in the order they were declared.</returns>
    /// <remarks>
    /// Shared by the solve path and by <see cref="Explain{T}"/>, so the two agree on what the
    /// theorem's constraints are: a rewriter changes the system, and a diagnostic that read the
    /// unre-written constraints would report a conflict the solver never saw.
    /// </remarks>
    private IEnumerable<LambdaExpression> GetConstraintsToAssert<T>()
    {
        var constraintsToAssert = this.constraints;

        // Global rewriter registered? IsDefined answers without allocating, so the common
        // no-rewriter case pays nothing; the attribute itself is read only when one is present.
        if (typeof(T).IsDefined(typeof(TheoremGlobalRewriterAttribute), false))
        {
            var rewriterAttr = typeof(T).GetCustomAttributes<TheoremGlobalRewriterAttribute>(false).Single();

            // Make sure the specified rewriter type implements the ITheoremGlobalRewriter.
            var rewriterType = rewriterAttr.RewriterType;

            if (!typeof(ITheoremGlobalRewriter).IsAssignableFrom(rewriterType))
            {
                throw new InvalidOperationException("Invalid global rewriter type definition. Did you implement ITheoremGlobalRewriter?");
            }

            // Assume a parameterless public constructor to new up the rewriter.
            var rewriter = (ITheoremGlobalRewriter)Activator.CreateInstance(rewriterType)!;

            // Do the rewrite.
            constraintsToAssert = rewriter.Rewrite(constraintsToAssert);
        }

        return constraintsToAssert;
    }

    /// <summary>
    /// Asserts a Boolean term into the <see cref="Solver"/> or <see cref="Optimize"/> the theorem
    /// is being checked with - the one dispatch on the two forms a <see cref="Z3Object"/> approach
    /// can take.
    /// </summary>
    /// <param name="approach">The <see cref="Solver"/> or <see cref="Optimize"/> to assert into.</param>
    /// <param name="expression">The Boolean term to assert.</param>
    private static void Assert(Z3Object approach, BoolExpr expression)
    {
        switch (approach)
        {
            case Solver solver:
                solver.Assert(expression);
                break;
            case Optimize optimize:
                optimize.Assert(expression);
                break;
        }
    }

    /// <summary>
    /// Asserts, for every scalar symbol whose CLR type is a bounded integer, that the symbol lies
    /// within the range of that type.
    /// </summary>
    /// <param name="context">Z3 context.</param>
    /// <param name="approach">The <see cref="Solver"/> or <see cref="Optimize"/> to assert into.</param>
    /// <param name="environment">Environment with bindings of theorem variables to Z3 handles.</param>
    /// <remarks>
    /// <para>
    /// A <c>short</c>, <c>int</c>, <c>long</c> or <see cref="DateTime"/> symbol is an unbounded
    /// Z3 integer, so without this a constraint no value of the type can satisfy - a
    /// <c>short</c> equal to 40000, a <see cref="DateTime"/> after <see cref="DateTime.MaxValue"/>
    /// - still had a model, and the read back then failed. With it the theorem is unsatisfiable,
    /// which is the true answer, and an optimisation with no other bound on the symbol returns
    /// the extreme of the type rather than whatever Z3 happened to pick. See #87.
    /// </para>
    /// <para>
    /// Only scalars are bounded. A collection is an array from <c>Int</c> to the element sort,
    /// its length is not known here - it comes from the instance when the solution is read - and
    /// bounding every element would take a quantifier, which can cost Z3 its completeness. So an
    /// element is read with a checked conversion instead, and a value outside its type is loud
    /// rather than wrong.
    /// </para>
    /// <para>
    /// The bounds are not logged: the log shows the constraints the caller wrote.
    /// </para>
    /// </remarks>
    private static void AssertBounds(Context context, Z3Object approach, Environment environment)
    {
        foreach ((MemberInfo member, Environment child) in environment.Properties)
        {
            if (child.Expr is IntExpr symbol && GetBounds(Type.GetTypeCode(SymbolType(member))) is (long low, long high))
            {
                BoolExpr bounds = context.MkAnd(
                    context.MkGe(symbol, context.MkInt(low)),
                    context.MkLe(symbol, context.MkInt(high)));

                Assert(approach, bounds);
            }

            AssertBounds(context, approach, child);
        }
    }

    /// <summary>
    /// The range of values a CLR type can hold, for the types that travel through Z3 as an
    /// integer, or <see langword="null"/> for a type with no such range.
    /// </summary>
    /// <param name="typeCode">The type code of the CLR type.</param>
    /// <returns>The inclusive range, or <see langword="null"/>.</returns>
    /// <remarks>
    /// A <see cref="DateTime"/> is its ticks (#83), so its range is
    /// <see cref="DateTime.MinValue"/> to <see cref="DateTime.MaxValue"/> in ticks.
    /// <para>
    /// <see cref="ExpressionVisitor"/> uses the same ranges to wrap a narrowing integer conversion.
    /// </para>
    /// </remarks>
    internal static (long Low, long High)? GetBounds(TypeCode typeCode)
    {
        return typeCode switch
        {
            TypeCode.SByte => (sbyte.MinValue, sbyte.MaxValue),
            TypeCode.Byte => (byte.MinValue, byte.MaxValue),
            TypeCode.Int16 => (short.MinValue, short.MaxValue),
            TypeCode.UInt16 => (ushort.MinValue, ushort.MaxValue),
            TypeCode.Int32 => (int.MinValue, int.MaxValue),
            TypeCode.Int64 => (long.MinValue, long.MaxValue),
            TypeCode.DateTime => (DateTime.MinValue.Ticks, DateTime.MaxValue.Ticks),
            _ => null,
        };
    }

    /// <summary>
    /// The CLR type a member is solved as: its declared type, or the type a
    /// <see cref="TheoremVariableTypeMappingAttribute"/> on that type maps it to.
    /// </summary>
    /// <param name="member">The property or field.</param>
    /// <returns>The type the symbol is declared and read as.</returns>
    private static Type SymbolType(MemberInfo member)
    {
        return MappedType(MemberClrType(member));
    }

    /// <summary>
    /// The type a CLR type stands for in a theorem: itself, or the type a
    /// <see cref="TheoremVariableTypeMappingAttribute"/> on it maps it to.
    /// </summary>
    /// <param name="type">A declared CLR type, of a member or of a converted constant.</param>
    /// <returns>The type the symbol is declared and read as.</returns>
    /// <remarks>
    /// The environment builder, the bounds asserter, the marshaller and the expression visitor all
    /// have to agree on this answer. They asked the mapping separately and the visitor did not ask
    /// at all, so a mapped type was a real symbol in the environment and an untranslatable
    /// constant in the predicate.
    /// </remarks>
    internal static Type MappedType(Type type)
    {
        return GetTypeMapping(type)?.RegularType ?? type;
    }

    /// <summary>
    /// The declared CLR type of a property or field.
    /// </summary>
    /// <param name="member">The property or field.</param>
    /// <returns>The member's <see cref="PropertyInfo.PropertyType"/> or <see cref="FieldInfo.FieldType"/>.</returns>
    private static Type MemberClrType(MemberInfo member)
    {
        return member switch
        {
            PropertyInfo property => property.PropertyType,
            FieldInfo field => field.FieldType,
            _ => throw new NotSupportedException(),
        };
    }

    /// <summary>
    /// The <see cref="TheoremVariableTypeMappingAttribute"/> declared on a type, cached across
    /// solves.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The environment builder, the bounds asserter and the marshaller each ask this of the same
    /// member types on every solve, and the answer is fixed for the life of the type. Caching it
    /// turns the common no-mapping case - the great majority of members - from a reflection call
    /// and an array allocation per member per solve into a table lookup. A type with no mapping
    /// caches an entry holding null, so absence is cached as cheaply as presence.
    /// </para>
    /// <para>
    /// This cache and the member caches below are <see cref="ConditionalWeakTable{TKey, TValue}"/>s
    /// rather than dictionaries, because they live as long as the library does. A dictionary would
    /// hold every type it had seen, so a type from a collectible assembly - a plugin the host
    /// reloads, a script it compiles - would keep that assembly loaded for good. A weak table drops
    /// its entry when nothing else holds the type, and an entry's value referring back to its key,
    /// as a <see cref="PropertyInfo"/> does through its declaring type, does not keep the key alive.
    /// </para>
    /// </remarks>
    private static readonly ConditionalWeakTable<Type, TypeMappingEntry> TypeMappings = new();

    /// <summary>
    /// The <see cref="TheoremVariableTypeMappingAttribute"/> declared on <paramref name="type"/>,
    /// or <see langword="null"/> if it has none.
    /// </summary>
    /// <param name="type">The CLR type to read the mapping from.</param>
    /// <returns>The mapping attribute, or <see langword="null"/>.</returns>
    private static TheoremVariableTypeMappingAttribute? GetTypeMapping(Type type)
    {
        return TypeMappings.GetValue(
            type,
            static t => new TypeMappingEntry(t.GetCustomAttributes<TheoremVariableTypeMappingAttribute>(false).SingleOrDefault())).Mapping;
    }

    /// <summary>
    /// A cached type mapping, or its absence: a <see cref="ConditionalWeakTable{TKey, TValue}"/>
    /// value cannot be null, so a type with no mapping needs an entry to say so.
    /// </summary>
    /// <param name="Mapping">The type's mapping attribute, or <see langword="null"/>.</param>
    private sealed record TypeMappingEntry(TheoremVariableTypeMappingAttribute? Mapping);

    /// <summary>
    /// The public instance properties of a type, cached across solves.
    /// </summary>
    /// <remarks>
    /// <see cref="Type.GetProperties(BindingFlags)"/> hands back a fresh array on every call, so
    /// the environment builder allocated one per type on every solve to walk the same fixed set of
    /// members. The cached array is only ever read, never mutated, so sharing one instance is safe.
    /// Weak for the same reason as <see cref="TypeMappings"/>.
    /// </remarks>
    private static readonly ConditionalWeakTable<Type, PropertyInfo[]> PublicInstanceProperties = new();

    /// <summary>
    /// The public instance fields of a type, cached across solves, for the same reasons as
    /// <see cref="PublicInstanceProperties"/>.
    /// </summary>
    private static readonly ConditionalWeakTable<Type, FieldInfo[]> PublicInstanceFields = new();

    /// <summary>Gets the cached public instance properties of <paramref name="type"/>.</summary>
    private static PropertyInfo[] GetPublicInstanceProperties(Type type)
    {
        return PublicInstanceProperties.GetValue(type, static t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance));
    }

    /// <summary>Gets the cached public instance fields of <paramref name="type"/>.</summary>
    private static FieldInfo[] GetPublicInstanceFields(Type type)
    {
        return PublicInstanceFields.GetValue(type, static t => t.GetFields(BindingFlags.Public | BindingFlags.Instance));
    }

    /// <summary>
    /// Gets the Z3 sort a symbol of the given CLR type is declared with, or <see langword="null"/>
    /// if the type is not one the library maps.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is the only mapping from CLR type to sort. A scalar symbol is a constant of this sort,
    /// and a collection symbol is a Z3 array from <c>Int</c> to it, so the two cannot disagree -
    /// there is nothing else to consult. Collections used to carry a mapping of their own, and
    /// only its <c>int</c> row agreed with this one; every other element type declared a domain or
    /// range that contradicted how its elements were constrained and read back. See #64.
    /// </para>
    /// <para>
    /// <see cref="ExpressionVisitor"/> asks the same question when a constraint converts between
    /// CLR types: whether the conversion is a no-op, an integer-to-real, or a real-to-integer
    /// depends only on the sorts the two types map to here. See #76.
    /// </para>
    /// </remarks>
    internal static Sort? TryGetSymbolSort(Context context, TypeCode typeCode)
    {
        return typeCode switch
        {
            TypeCode.String => context.StringSort,
            TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16 or TypeCode.Int32 or TypeCode.Int64 or TypeCode.DateTime => context.IntSort,
            TypeCode.Boolean => context.BoolSort,
            TypeCode.Single or TypeCode.Decimal or TypeCode.Double => context.RealSort,
            TypeCode.UInt32 or TypeCode.UInt64 => context.MkBitVecSort(BitVectorWidth(typeCode)!.Value),
            _ => null,
        };
    }

    /// <summary>
    /// The width, in bits, of the Z3 bit-vector a fixed-width unsigned CLR type maps to, or
    /// <see langword="null"/> for a type that is not a bit-vector.
    /// </summary>
    /// <param name="typeCode">The type code of the CLR type.</param>
    /// <returns>The bit width, or <see langword="null"/>.</returns>
    /// <remarks>
    /// <para>
    /// <c>uint</c> and <c>ulong</c> travel through Z3 as bit-vectors of their width - so they
    /// carry wrapping arithmetic, bitwise operators and shifts, which a mathematical integer has
    /// no counterpart for.
    /// </para>
    /// <para>
    /// <c>byte</c>, <c>sbyte</c> and <c>ushort</c> are not bit-vectors: C# promotes them to
    /// <c>int</c> in every expression, so such a symbol could never keep a bit-vector sort through
    /// a constraint. They map to the integer sort instead, bounded to their range like
    /// <c>short</c> - so they support equality, ordering and arithmetic but not bitwise operators,
    /// which need one of the bit-vector types above.
    /// </para>
    /// </remarks>
    internal static uint? BitVectorWidth(TypeCode typeCode)
    {
        return typeCode switch
        {
            TypeCode.UInt32 => 32,
            TypeCode.UInt64 => 64,
            _ => null,
        };
    }

    private Environment GetEnvironment(Context context, Type targetType)
    {
        return GetEnvironment(context, targetType, targetType.Name);
    }

    private Environment GetEnvironment(Context context, Type targetType, string prefix)
    {
        var toReturn = new Environment();

        if (IsCollection(targetType))
        {
            Type? elType;

            if (targetType.IsArray)
            {
                elType = targetType.GetElementType();
            }
            else
            {
                elType = targetType.GetGenericArguments()[0];
            }

            TypeCode elTypeCode = Type.GetTypeCode(elType);

            // Constants mode: the collection gets no array constant at all. Its environment is the
            // per-element factory, and each element's constant comes into being the first time the
            // constraints read it - so a collection nothing reads costs nothing, and an element
            // named by index carries that index in its symbol name.
            if (this.DefaultCollectionHandling == CollectionHandling.Constants)
            {
                return new MultipleEnvironment(prefix, elType!);
            }

            if (elTypeCode == TypeCode.Object)
            {
                // A nested collection - int[][], List<int[]>, and so on - is an array whose range is
                // the sort an array of the element type gets, so the row sort is computed from the
                // element type rather than from a scalar mapping. A Select on the outer array then
                // yields a row, which the read-back descends into. See #64.
                if (IsCollection(elType!))
                {
                    toReturn.Expr = context.MkArrayConst(prefix, context.IntSort, CollectionSort(context, elType!));
                    toReturn.IsArray = true;

                    return toReturn;
                }

                toReturn.IsArray = true;

                foreach (PropertyInfo parameter in GetPublicInstanceProperties(elType!))
                {
                    var newPrefix = parameter.Name;

                    if (!string.IsNullOrEmpty(prefix))
                    {
                        newPrefix = $"{prefix}_{newPrefix}";
                    }

                    toReturn.Properties[parameter] = GetEnvironment(context, parameter, newPrefix, true);
                }

                return toReturn;
            }

            // Elements are always read back with an integer index - ConvertZ3Expression selects
            // with MkInt(i) - so the domain is Int whatever the element type. The range is the
            // sort a scalar of that type would get, from the one mapping both share. See #64.
            Sort elementSort = TryGetSymbolSort(context, elTypeCode)
                ?? throw new NotSupportedException($"Unsupported member type {targetType.FullName}");

            toReturn.Expr = context.MkArrayConst(prefix, context.IntSort, elementSort);
        }
        else
        {
            foreach (var parameter in GetPublicInstanceProperties(targetType))
            {
                var newPrefix = parameter.Name;
                if (!string.IsNullOrEmpty(prefix))
                {
                    newPrefix = $"{prefix}_{newPrefix}";
                }

                toReturn.Properties[parameter] = GetEnvironment(context, parameter, newPrefix, false);
            }

            foreach (var parameter in GetPublicInstanceFields(targetType))
            {
                var newPrefix = parameter.Name;
                if (!string.IsNullOrEmpty(prefix))
                {
                    newPrefix = $"{prefix}_{newPrefix}";
                }

                toReturn.Properties[parameter] = GetEnvironment(context, parameter, newPrefix, false);
            }
        }

        return toReturn;
    }

    /// <summary>
    /// Gets the Z3 sort a symbol of the given collection type is modelled with: an array from an
    /// integer index to the sort of the element type.
    /// </summary>
    /// <param name="context">Z3 context.</param>
    /// <param name="collectionType">A collection type, at any depth of nesting.</param>
    /// <returns>The array sort.</returns>
    /// <remarks>
    /// A nested collection recurses: the range of the outer array is the array sort of the element
    /// type, which is what makes a select on the outer array yield a row rather than a scalar.
    /// </remarks>
    /// <exception cref="NotSupportedException">An element type has no scalar sort mapping.</exception>
    private static Sort CollectionSort(Context context, Type collectionType)
    {
        Type elementType = (collectionType.IsArray ? collectionType.GetElementType() : collectionType.GetGenericArguments()[0])
            ?? throw new NotSupportedException($"Unsupported untyped array parameter type for {collectionType.FullName}.");

        if (IsCollection(elementType))
        {
            return context.MkArraySort(context.IntSort, CollectionSort(context, elementType));
        }

        Sort elementSort = TryGetSymbolSort(context, Type.GetTypeCode(elementType))
            ?? throw new NotSupportedException($"Unsupported member type {collectionType.FullName}");

        return context.MkArraySort(context.IntSort, elementSort);
    }

    private Environment GetEnvironment(Context context, MemberInfo parameter, string prefix, bool isArray)
    {
        var toReturn = new Environment();

        var parameterType = MappedType(MemberClrType(parameter));

        // Map the environment onto Z3-compatible types.
        Expr constrExp;
        if (!isArray)
        {
            // To deal correctly with nested properties, we can't just use the property name.
            // That breaks with ValueTuples with arity of 8 or higher because those have
            // both x.Item1 and x.Rest.Item1, and if we call both of those "Item1" they become
            // indistinguishable. Using the prefix means those become ValueTuple`8_Item1 and
            // ValueTuple`8_Rest_Item1.
            string name = prefix;
            TypeCode typeCode = Type.GetTypeCode(parameterType);

            // A member declared as a bit-vector is a bit-vector constant whatever its CLR type is:
            // the declared width, not the type, fixes the sort. Intercepted before the type-based
            // mapping so the declared width always wins, and never for an array element, whose sort
            // is the array's range and not the member's own.
            if (parameter.GetCustomAttributes<BitVecWidthAttribute>(false).SingleOrDefault() is { } bitVecWidth)
            {
                toReturn.Expr = context.MkBVConst(name, bitVecWidth.Width);
                return toReturn;
            }

            // A Rational member is a scalar real, not a complex object. Without this guard the
            // TypeCode.Object branch below decomposes it into Numerator/Denominator integer
            // symbols with no Expr of its own, and any constraint over the member crashes with a
            // NullReferenceException deep inside Microsoft.Z3 (MkGt on a null ArithExpr).
            if (parameterType == typeof(Rational))
            {
                toReturn.Expr = context.MkRealConst(name);
                return toReturn;
            }

            if (typeCode == TypeCode.Object)
            {
                return GetEnvironment(context, parameterType, prefix);
            }

            Sort sort = TryGetSymbolSort(context, typeCode)
                ?? throw new NotSupportedException("Unsupported parameter type for " + name + ".");

            constrExp = context.MkConst(name, sort);
        }
        else
        {
            // One Z3 array per property of the element type, indexed by position. Domain and
            // range are chosen exactly as for a collection of the property type. See #64.
            Sort elementSort = TryGetSymbolSort(context, Type.GetTypeCode(parameterType))
                ?? throw new NotSupportedException($"Only one level of object collections is currently supported, 2 levels detected with prefix {prefix}");

            constrExp = context.MkArrayConst(prefix, context.IntSort, elementSort);
        }

        toReturn.Expr = constrExp;

        return toReturn;
    }

    private static object ConvertZ3Expression(object destinationObject, Context context, Model model, Environment subEnv, MemberInfo parameter, object? template)
    {
        // Normalize types when facing Z3. Theorem variable type mappings allow for strong
        // typing within the theorem, while underlying variable representations are Z3-
        // friendly types.
        var parameterType = MappedType(MemberClrType(parameter));

        object value;
        TypeCode typeCode = Type.GetTypeCode(parameterType);
        if (typeCode == TypeCode.Object)
        {
            // A Rational member is a scalar real, not a complex object. Without this guard the
            // TypeCode.Object fallthrough below decomposes it into Numerator/Denominator integer
            // symbols with no Expr of its own, and any constraint over the member crashes with a
            // NullReferenceException deep inside Microsoft.Z3 (MkGt on a null ArithExpr).
            if (parameterType == typeof(Rational))
            {
                // Read it back as the exact fraction, rather than recursing into the
                // complex-object construction path below, which has no environment members to
                // work from. completion: an unconstrained real symbol carries no interpretation
                // in the model; completion makes Z3 answer with its default (0) instead of
                // handing back the unevaluated RealExpr.
                value = ReadRational(
                    (RatNum)model.Eval(subEnv.Expr ?? throw new ArgumentException(
                        $"A Rational member requires {nameof(subEnv)}.{nameof(subEnv.Expr)} to be non-null",
                        nameof(subEnv)), completion: true),
                    parameter.Name);
            }
            else if (IsCollection(parameterType))
            {
                // Only a collection reads its member off the template, and only for the length:
                // a solution never resizes a collection, so the length comes from the template's
                // collection or, failing that, from the one the destination instance initialised.
                // A scalar member's getter is never read: its value on the template is of no use,
                // and reading it would run a getter that may throw or have side effects. This is
                // the upstream form of #116, which the fork's per-member eager read bypassed.
                object? existingMember = GetMemberValue(parameter, template) ?? GetMemberValue(parameter, destinationObject);

                // Constants mode: the collection has no array constant at all, so there is nothing
                // to Select. Each element the constraints named carries a constant of its own in
                // the collection's sub-environments, and that is what is read back.
                value = subEnv is MultipleEnvironment multiEnv
                    ? ReadConstantsCollection(multiEnv, context, model, parameter, parameterType, existingMember)
                    : ReadArrayCollection(subEnv, context, model, parameter, parameterType, existingMember);
            }
            else
            {
                // A nested environment descends into the member's sub-environment; the template
                // member supplies the nested instance's own collection lengths. Reading it here
                // is what the scalar branch above deliberately does not do.
                value = GetSolution(parameterType, context, model, subEnv, GetMemberValue(parameter, template));
            }
        }
        else
        {
            Expr subEnvExpr = subEnv.Expr ?? throw new ArgumentException(
                $"nameof(ConvertZ3Expression) requires {nameof(subEnv)}.{nameof(subEnv.Expr)} to be non-null",
                nameof(subEnv));

            Expr val = EvaluateWithCompletion(model, subEnvExpr);
            value = ReadZ3Value(val, typeCode, parameter.Name, null);
        }

        // If there was a type mapping, we need to convert back to the original type.
        // In that case we expect a constructor with the mapped type to be available.
        if (MappedType(MemberClrType(parameter)) != MemberClrType(parameter))
        {
            if (parameter is PropertyInfo propertyInfo)
            {
                var ctor = propertyInfo.PropertyType.GetConstructor([parameterType])
                    ?? throw new InvalidOperationException("Could not construct an instance of the mapped type " + propertyInfo.PropertyType.Name + ". No public constructor with parameter type " + parameterType + " found.");

                value = ctor.Invoke([value!]);
            }
            if (parameter is FieldInfo fieldInfo)
            {
                var ctor = fieldInfo.FieldType.GetConstructor([parameterType])
                    ?? throw new InvalidOperationException("Could not construct an instance of the mapped type " + fieldInfo.FieldType.Name + ". No public constructor with parameter type " + parameterType + " found.");

                value = ctor.Invoke([value!]);
            }
        }

        return value!;
    }

    /// <summary>
    /// Reads a collection modelled as a Z3 array (<see cref="CollectionHandling.Array"/>) back into
    /// CLR values, descending into a row when the element type is itself a collection.
    /// </summary>
    /// <param name="env">The collection's environment, whose expression is the array constant.</param>
    /// <param name="context">Z3 context.</param>
    /// <param name="model">The model the theorem was satisfied in.</param>
    /// <param name="parameter">The member holding the collection, for the diagnostics.</param>
    /// <param name="parameterType">The CLR type of the collection.</param>
    /// <param name="existingMember">
    /// The collection on the template or on the instance, whose length the solution keeps, or
    /// <see langword="null"/>.
    /// </param>
    /// <returns>The collection, as a CLR array or collection instance.</returns>
    /// <remarks>
    /// A solution never changes the length of a collection, so the length has to come from
    /// somewhere: the collection on the template passed to <c>NewTheorem</c>, or failing that the
    /// one already on the instance - its initialiser. A value tuple has nowhere to put an
    /// initialiser and an anonymous instance is created uninitialised, so for those the template is
    /// the only source. With neither, say so by name rather than fail on the null. See #53 and #78.
    /// </remarks>
    /// <exception cref="NotSupportedException">The collection has no length to read.</exception>
    private static object ReadArrayCollection(
        Environment env,
        Context context,
        Model model,
        MemberInfo parameter,
        Type parameterType,
        object? existingMember)
    {
        Type eltType = (parameterType.IsArray ? parameterType.GetElementType() : parameterType.GetGenericArguments()[0])
            ?? throw new NotSupportedException("Unsupported untyped array parameter type for " + parameter.Name + ".");

        var arrVal = (ArrayExpr)(env.Expr ?? throw new ArgumentException(
            $"nameof(ReadArrayCollection) requires {nameof(env)}.{nameof(env.Expr)} to be non-null",
            nameof(env)));

        if (existingMember is not ICollection existing)
        {
            throw new NotSupportedException(
                $"Collection symbol {parameter.Name} has no length. A collection must be pre-sized: initialise it on the environment type, or pass an instance with it initialised to NewTheorem.");
        }

        int existingLength = existing.Count;

        // Fill a typed array in place, rather than an ArrayList that keeps a boxed object[]
        // backing store and is then copied into a typed array by ToArray. The element values
        // are still boxed to pass through SetValue, as they were to pass through Add.
        Array results = Array.CreateInstance(eltType, existingLength);

        TypeCode eltTypeCode = Type.GetTypeCode(eltType);

        for (int i = 0; i < existingLength; i++)
        {
            Expr element = context.MkSelect(arrVal, context.MkInt(i));

            // A row of a nested collection: the select yields the row's array, and the row is read
            // by the same reader as any other collection. Its environment is the selected term, so
            // the recursion needs nothing but the term itself - at any depth of nesting.
            object? value = IsCollection(eltType)
                ? ReadArrayCollection(new Environment { Expr = element }, context, model, parameter, eltType, ElementAt(existingMember, i))
                : ReadZ3Value(EvaluateWithCompletion(model, element), eltTypeCode, parameter.Name, eltType);

            results.SetValue(value, i);
        }

        return parameterType.IsArray ? results : Activator.CreateInstance(parameterType, results)!;
    }

    /// <summary>
    /// Reads a collection modelled as one Z3 constant per element
    /// (<see cref="CollectionHandling.Constants"/>) back into CLR values.
    /// </summary>
    /// <param name="multiEnv">The collection's per-element environment.</param>
    /// <param name="context">Z3 context.</param>
    /// <param name="model">The model the theorem was satisfied in.</param>
    /// <param name="parameter">The member holding the collection, for the diagnostics.</param>
    /// <param name="parameterType">The CLR type of the collection.</param>
    /// <param name="existingMember">
    /// The collection on the template or on the instance, whose length the solution keeps, or
    /// <see langword="null"/> when there is none.
    /// </param>
    /// <returns>The collection, as a CLR array or collection instance.</returns>
    /// <remarks>
    /// Only the indices the constraints read carry a constant, so the length is the greater of the
    /// one <paramref name="existingMember"/> supplies and one past the highest materialised index.
    /// An index that carries no constant is free - any value satisfies the theorem - and it comes
    /// back as the element type's default rather than as a null that a value-type array cannot
    /// hold. A length no constant and no template accounts for is not guessed: the collection is
    /// as long as what is known about it.
    /// </remarks>
    private static object ReadConstantsCollection(
        MultipleEnvironment multiEnv,
        Context context,
        Model model,
        MemberInfo parameter,
        Type parameterType,
        object? existingMember)
    {
        Type eltType = (parameterType.IsArray ? parameterType.GetElementType() : parameterType.GetGenericArguments()[0])
            ?? throw new NotSupportedException("Unsupported untyped array parameter type for " + parameter.Name + ".");
        TypeCode eltTypeCode = Type.GetTypeCode(eltType);

        int length = existingMember is ICollection existing ? existing.Count : 0;

        foreach (object index in multiEnv.SubEnvironments.Keys)
        {
            if (index is int position && position >= length)
            {
                length = position + 1;
            }
        }

        Array results = Array.CreateInstance(eltType, length);

        for (int i = 0; i < length; i++)
        {
            object? element = null;

            if (multiEnv.SubEnvironments.TryGetValue(i, out Environment? elementEnv))
            {
                if (elementEnv is MultipleEnvironment nested)
                {
                    element = ReadConstantsCollection(nested, context, model, parameter, eltType, ElementAt(existingMember, i));
                }
                else if (elementEnv.Expr is { } elementExpr)
                {
                    element = ReadZ3Value(EvaluateWithCompletion(model, elementExpr), eltTypeCode, parameter.Name, eltType);
                }
            }

            if (element is null && eltType.IsValueType)
            {
                element = Activator.CreateInstance(eltType);
            }

            results.SetValue(element, i);
        }

        return parameterType.IsArray ? results : Activator.CreateInstance(parameterType, results)!;
    }

    /// <summary>
    /// Reads the element at <paramref name="index"/> off a collection, or returns
    /// <see langword="null"/> when the collection has no such element.
    /// </summary>
    /// <param name="collection">The collection to read, or <see langword="null"/>.</param>
    /// <param name="index">The zero-based position to read.</param>
    /// <returns>The element, or <see langword="null"/>.</returns>
    private static object? ElementAt(object? collection, int index)
    {
        if (collection is not IEnumerable sequence)
        {
            return null;
        }

        int current = 0;
        foreach (object? item in sequence)
        {
            if (current++ == index)
            {
                return item;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads a <see cref="DateTime"/> symbol back from the ticks Z3 holds it as.
    /// </summary>
    /// <remarks>
    /// A scalar <see cref="DateTime"/> symbol is bounded to the range of the type when the
    /// constraints are asserted (#87), so for a scalar this guard cannot fire. A collection
    /// element is not bounded - its length is not known when the constraints are asserted - so
    /// an element constrained beyond the range still has a model and still reaches here, and this
    /// throws naming the symbol and the range rather than letting the <see cref="DateTime"/>
    /// constructor complain about a parameter. The same trade-off as the checked read of a
    /// <c>short</c> element: loud rather than wrong.
    /// </remarks>
    private static DateTime ToDateTime(long ticks, string name)
    {
        if (ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
        {
            throw new OverflowException(
                $"The value Z3 chose for the DateTime symbol {name} is outside the range a DateTime can hold, 0001-01-01 to 9999-12-31. See https://github.com/endjin/Z3.Linq/issues/87.");
        }

        return new DateTime(ticks, DateTimeKind.Utc);
    }

    /// <summary>
    /// Reads <paramref name="member"/> off <paramref name="instance"/>, or returns
    /// <see langword="null"/> if there is no instance to read it from.
    /// </summary>
    private static object? GetMemberValue(MemberInfo member, object? instance)
    {
        return instance is null ? null : member switch
        {
            PropertyInfo property => property.GetValue(instance),
            FieldInfo field => field.GetValue(instance),
            _ => null,
        };
    }

    /// <summary>
    /// Reads the CLR value of a solved symbol from the term the model evaluated it to - the one
    /// reader the scalar path and the collection-element path share.
    /// </summary>
    /// <param name="expr">The model value of the symbol, or of one collection element.</param>
    /// <param name="typeCode">The type code of the CLR type to read it as.</param>
    /// <param name="symbolName">The symbol's name, for the diagnostics.</param>
    /// <param name="elementType">
    /// The element type when reading a collection element, or <see langword="null"/> for a scalar.
    /// It only shapes the "unsupported type" message; the two paths read every supported type
    /// identically.
    /// </param>
    /// <returns>The boxed CLR value.</returns>
    /// <remarks>
    /// A bounded integer is read with a checked cast. #87 bounds a scalar symbol to its type's
    /// range, so a scalar can never be out of range here; a collection element is not bounded - its
    /// length is not known when the constraints are asserted - so Z3 can pick a value no such type
    /// can hold, and the checked cast makes that loud rather than wrapping it into a plausible wrong
    /// answer. A <see cref="DateTime"/> is read from its ticks on the UTC timeline, the encoding the
    /// write path uses. See #63, #83 and #87.
    /// </remarks>
    private static object ReadZ3Value(Expr expr, TypeCode typeCode, string symbolName, Type? elementType)
    {
        return typeCode switch
        {
            TypeCode.String => expr.String,
            TypeCode.Int16 => (short)ReadNarrow(expr, symbolName, short.MinValue, short.MaxValue),
            TypeCode.SByte => (sbyte)ReadNarrow(expr, symbolName, sbyte.MinValue, sbyte.MaxValue),
            TypeCode.Byte => (byte)ReadNarrow(expr, symbolName, byte.MinValue, byte.MaxValue),
            TypeCode.UInt16 => (ushort)ReadNarrow(expr, symbolName, ushort.MinValue, ushort.MaxValue),
            TypeCode.Int32 => (int)ReadNarrow(expr, symbolName, int.MinValue, int.MaxValue),
            TypeCode.Int64 => ReadIntegral(expr),
            TypeCode.UInt32 => (uint)((BitVecNum)expr).UInt64,
            TypeCode.UInt64 => ((BitVecNum)expr).UInt64,
            TypeCode.DateTime => ToDateTime(((IntNum)expr).Int64, symbolName),
            TypeCode.Boolean => expr.IsTrue,
            TypeCode.Single => (float)ReadRatNum((RatNum)expr),
            TypeCode.Decimal => ParseZ3Decimal(((RatNum)expr).ToDecimalString(128)),
            TypeCode.Double => ReadRatNum((RatNum)expr),
            _ => throw new NotSupportedException(elementType is null
                ? "Unsupported parameter type for " + symbolName + "."
                : $"Unsupported array parameter type for {symbolName} and array element type {elementType.Name}."),
        };
    }

    /// <summary>
    /// Reads a <see cref="Rational"/> symbol back from the exact fraction Z3 holds it as. The
    /// constructor re-reduces, so a model like 2/4 materialises as 1/2.
    /// </summary>
    /// <param name="val">The model value of the symbol.</param>
    /// <param name="name">The symbol's name, for the diagnostics.</param>
    /// <returns>The exact rational.</returns>
    /// <remarks>
    /// Real symbols are unbounded, so a satisfiable theorem can still choose a fraction whose
    /// numerator or denominator no <see cref="long"/> can hold (<c>t.X &gt; 1e30</c> is
    /// satisfiable in reals). The Z3 read would then throw naming neither the symbol nor the
    /// remedy; this throws <see cref="OverflowException"/> naming both (mirroring
    /// <see cref="ReadNarrow"/> and <see cref="ToDateTime"/>).
    /// </remarks>
    /// <exception cref="OverflowException">The fraction does not fit two 64-bit integers.</exception>
    private static Rational ReadRational(RatNum val, string name)
    {
        try
        {
            return new Rational(val.Numerator.Int64, val.Denominator.Int64);
        }
        catch (Z3Exception)
        {
            throw new OverflowException(
                $"The value Z3 chose for the rational symbol {name} has a numerator or denominator outside the Int64 range. " +
                "Bound the member (e.g. Where(t => t.X < 1e6)) to keep the model in range.");
        }
    }

    /// <summary>
    /// Reads an integral model value, which the integer theory and the bit-vector theory present as
    /// two different node types.
    /// </summary>
    /// <param name="expr">The model value.</param>
    /// <returns>The value, as a 64-bit integer.</returns>
    /// <remarks>
    /// A member declared with <see cref="BitVecWidthAttribute"/> surfaces as a
    /// <see cref="BitVecNum"/>, which is not an <see cref="IntNum"/> - casting it as one throws. A
    /// bit-vector is read through its unsigned value: the declared width already bounds it, and the
    /// unsigned reading is what makes a modular result (a wrapped sum, say) report the number the
    /// bit pattern denotes rather than an out-of-range signed one.
    /// </remarks>
    private static long ReadIntegral(Expr expr)
    {
        return expr is BitVecNum bitVector ? (long)bitVector.UInt64 : ((IntNum)expr).Int64;
    }

    /// <summary>
    /// Reads an integral model value and checks that it fits the narrower type it is read as,
    /// naming the symbol when it does not.
    /// </summary>
    /// <param name="expr">The model value.</param>
    /// <param name="symbolName">The symbol's name, for the message.</param>
    /// <param name="min">The lowest value the target type holds.</param>
    /// <param name="max">The highest value the target type holds.</param>
    /// <returns>The value, as a 64-bit integer, which the caller casts to the target type.</returns>
    /// <remarks>
    /// A scalar never reaches this out of range - #87 bounds it to its type's range - so this is
    /// the collection path, whose element cannot be bounded because its length is not known when
    /// the constraints are asserted. Naming the symbol is what turns "arithmetic overflow" into a
    /// diagnosis; a <see cref="DateTime"/> element has always been read this way.
    /// </remarks>
    /// <exception cref="OverflowException">The value does not fit the target type.</exception>
    private static long ReadNarrow(Expr expr, string symbolName, long min, long max)
    {
        long value = ReadIntegral(expr);
        if (value < min || value > max)
        {
            throw new OverflowException(
                $"A model value of {value} for {symbolName} does not fit the type it is read as. "
                + "A scalar is bounded to its type's range; a collection element is not, because its "
                + "length is unknown when the constraints are asserted, so Z3 may choose a value no "
                + "element of that type can hold.");
        }

        return value;
    }

    /// <summary>
    /// Parses the decimal string Z3 renders a real as into a <see cref="decimal"/>.
    /// </summary>
    /// <param name="value">The string from <c>RatNum.ToDecimalString</c>.</param>
    /// <returns>The parsed value.</returns>
    /// <remarks>
    /// Z3 marks an inexact value with a trailing <c>?</c>, which is trimmed before parsing. The
    /// string is invariant-culture whatever the caller's culture. See #52.
    /// </remarks>
    private static decimal ParseZ3Decimal(string value)
    {
        ReadOnlySpan<char> span = value.AsSpan();
        if (value.EndsWith('?'))
        {
            span = span[..^1];
        }

        return decimal.Parse(span, NumberStyles.Number, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Reads the exact rational Z3 holds for a real-valued symbol as the nearest
    /// <see cref="double"/>.
    /// </summary>
    /// <param name="value">The model value of the symbol.</param>
    /// <returns>The nearest <see cref="double"/> to the exact rational.</returns>
    /// <remarks>
    /// Reading the decimal rendering instead - <c>ToDecimalString(64)</c> - only works for values
    /// that terminate within the digits requested. Z3 marks the ones that do not with a trailing
    /// <c>?</c>, and a fixed number of digits cannot express a subnormal at all: at 32 places
    /// <see cref="float.Epsilon"/> renders as <c>0.00000000000000000000000000000000?</c>. Parsing
    /// the fraction keeps every value the CLR type can hold, including the exact fractions that
    /// <see cref="Rational"/> lets a theorem state. See #52, #87 and the marshalling tests that
    /// pinned the truncation.
    /// </remarks>
    private static double ReadRatNum(RatNum value)
    {
        BigInteger numerator = value.Numerator.BigInteger;
        BigInteger denominator = value.Denominator.BigInteger;

        if (numerator.IsZero)
        {
            return 0.0;
        }

        int sign = numerator.Sign;

        // Each term is brought down to 64 bits and its discarded exponent kept aside, so the two
        // casts stay in range whatever the magnitude of the fraction: a denominator of 2^1074 - the
        // rational of double.Epsilon - overflows a double on its own, while the quotient it forms
        // with a numerator of 1 does not.
        double scaledNumerator = ScaleToDouble(BigInteger.Abs(numerator), out int numeratorExponent);
        double scaledDenominator = ScaleToDouble(denominator, out int denominatorExponent);
        double magnitude = Math.ScaleB(scaledNumerator / scaledDenominator, numeratorExponent - denominatorExponent);

        return sign < 0 ? -magnitude : magnitude;
    }

    /// <summary>
    /// Converts a positive integer to a <see cref="double"/> carrying at most its 64 leading bits.
    /// </summary>
    /// <param name="value">The positive integer.</param>
    /// <param name="exponent">The power of two the value was divided by, before the cast.</param>
    /// <returns>The converted value, equal to <paramref name="value"/> divided by 2^<paramref name="exponent"/>.</returns>
    private static double ScaleToDouble(BigInteger value, out int exponent)
    {
        int bits = BitLength(value);
        if (bits <= 64)
        {
            exponent = 0;
            return (double)value;
        }

        exponent = bits - 64;
        return (double)(value >> exponent);
    }

    /// <summary>
    /// Counts the bits of a non-negative integer, so a magnitude can be scaled by powers of two.
    /// </summary>
    /// <param name="value">The integer.</param>
    /// <returns>The number of bits needed to write it, i.e. 1 for 1 and 0 for 0.</returns>
    private static int BitLength(BigInteger value) => (int)value.GetBitLength();

    /// <summary>
    /// Whether <paramref name="type"/> is one the library treats as a collection symbol: an
    /// array, or a generic type implementing <see cref="IEnumerable"/>.
    /// </summary>
    private static bool IsCollection(Type type)
    {
        return type.IsArray || (type.IsGenericType && typeof(IEnumerable).IsAssignableFrom(type.GetGenericTypeDefinition()));
    }

    /// <summary>
    /// Gets the solution object for the solved theorem.
    /// </summary>
    /// <typeparam name="T">Environment type to create an instance of.</typeparam>
    /// <param name="context">Z3 context.</param>
    /// <param name="model">Z3 model to evaluate theorem parameters under.</param>
    /// <param name="environment">Environment with bindings of theorem variables to Z3 handles.</param>
    /// <param name="template">An instance of <typeparamref name="T"/> whose collections give the solution's their length, or null.</param>
    /// <returns>Instance of the environment type with theorem-satisfying values.</returns>
    private static T GetSolution<T>(Context context, Model model, Environment environment, object? template)
    {
        Type t = typeof(T);
        return (T) GetSolution(t, context, model, environment, template);
    }

    /// <summary>
    /// Gets the solution object for the solved theorem.
    /// </summary>
    /// <param name="t">Environment type to create an instance of.</param>
    /// <param name="context">Z3 context.</param>
    /// <param name="model">Z3 model to evaluate theorem parameters under.</param>
    /// <param name="environment">Environment with bindings of theorem variables to Z3 handles.</param>
    /// <param name="template">An instance of <paramref name="t"/> whose collections give the solution's their length, or null.</param>
    /// <returns>Instance of the environment type with theorem-satisfying values.</returns>
    private static object GetSolution(Type t, Context context, Model model, Environment environment, object? template)
    {
        // Determine whether T is a compiler-generated type, indicating an anonymous type.
        // This check might not be reliable enough but works for now. IsDefined answers the
        // has-attribute question without materialising the attribute array.
        if (t.IsDefined(typeof(CompilerGeneratedAttribute), false))
        {
            // Anonymous types have a constructor that takes in values for all its properties.
            // However, we don't know the order and it's hard to correlate back the parameters
            // to the underlying properties. So, we want to bypass that constructor altogether
            // by using the FormatterServices to create an uninitialized (all-zero) instance.
            object result = RuntimeHelpers.GetUninitializedObject(t);

            // Here we take advantage of undesirable knowledge on how anonymous types are
            // implemented by the C# compiler. This is risky but we can live with it for
            // now in this POC. Because the properties are get-only, we need to perform
            // nominal matching with the corresponding backing fields.
            var fields = t.GetFields(BindingFlags.NonPublic | BindingFlags.Instance);
            foreach (var parameter in environment.Properties.Keys.Cast<PropertyInfo>())
            {
                // Mapping from property to field.
                var field = fields.SingleOrDefault(f => f.Name.StartsWith($"<{parameter.Name}>"));

                if (field == null) 
                {
                    continue;
                }

                var subEnv = environment.Properties[parameter];

                // The same marshaller a named environment uses, so an anonymous one supports the
                // same types - including a nested object, which is materialised by the recursion
                // inside ConvertZ3Expression rather than evaluated here. This branch used to carry
                // a marshaller of its own that handled bool and int, and evaluated the handle
                // before checking the type - so a nested object, whose handle is null, reached Z3
                // and surfaced as a NullReferenceException. See #75.
                //
                // The instance here is uninitialised, so a collection on it has no length of its own;
                // the one on the template - the instance passed to NewTheorem - supplies it. See #78.
                field.SetValue(result, ConvertZ3Expression(result, context, model, subEnv, parameter, template));
            }

            return result;
        }
        else if (!t.IsValueType && t.GetConstructor(Type.EmptyTypes) == null)
        {
            // A type built through a constructor rather than through property setters - most
            // notably a positional record, whose members are init-only and which has no public
            // parameterless constructor, so the branch below cannot run at all.
            return ConstructFromModel(t, context, model, environment, template);
        }
        else
        {
            // Straightforward case of having an "onymous type" at hand.
            object result = Activator.CreateInstance(t)!;

            foreach (var parameter in environment.Properties.Keys)
            {
                var subEnv = environment.Properties[parameter];

                // Evaluation of the values through the handle in the environment bindings.
                object value = ConvertZ3Expression(result, context, model, subEnv, parameter, template);

                switch (parameter)
                {
                    case PropertyInfo prop:
                        prop.SetValue(result, value, null);
                        break;
                    case FieldInfo field:
                        field.SetValue(result, value);
                        break;
                }
            }

            return result;
        }
    }

    /// <summary>
    /// Reconstructs the solution for a type initialised through a constructor rather than through
    /// property setters: a positional record, or any immutable type whose only constructor takes the
    /// bound members as parameters.
    /// </summary>
    /// <param name="t">Environment type to create an instance of.</param>
    /// <param name="context">Z3 context.</param>
    /// <param name="model">Z3 model to evaluate theorem parameters under.</param>
    /// <param name="environment">Environment with bindings of theorem variables to Z3 handles.</param>
    /// <param name="template">An instance of <paramref name="t"/> whose collections give the solution's their length, or null.</param>
    /// <returns>Instance of the environment type with theorem-satisfying values.</returns>
    /// <exception cref="NotSupportedException">No constructor's parameters can all be read from the environment.</exception>
    /// <remarks>
    /// Each constructor parameter is matched to an environment-bound member by name and passed
    /// positionally, so the order the environment happens to hold its members in never decides the
    /// order the constructor receives them in.
    /// </remarks>
    private static object ConstructFromModel(Type t, Context context, Model model, Environment environment, object? template)
    {
        var membersByName = environment.Properties.Keys
            .ToDictionary(m => m.Name, StringComparer.Ordinal);

        // The primary constructor is the one every parameter of which can be read from the
        // environment; a type may carry others (a copy constructor, a convenience overload), so the
        // longest match is the one that initialises the most members.
        ConstructorInfo ctor = t.GetConstructors()
            .Where(c => c.GetParameters().Length > 0
                && c.GetParameters().All(p => p.Name is not null && membersByName.ContainsKey(p.Name)))
            .OrderByDescending(c => c.GetParameters().Length)
            .FirstOrDefault()
            ?? throw new NotSupportedException(
                $"Type {t.Name} has no parameterless constructor and no constructor whose parameters "
                + $"match the theorem environment members ({string.Join(", ", membersByName.Keys)}).");

        ParameterInfo[] parameters = ctor.GetParameters();
        var arguments = new object?[parameters.Length];

        for (int i = 0; i < parameters.Length; i++)
        {
            MemberInfo member = membersByName[parameters[i].Name!];

            // Only a collection-valued member reads the destination object, and the instance being
            // built here does not exist yet: the template supplies the length instead, exactly as
            // it does for a named environment.
            arguments[i] = ConvertZ3Expression(
                null!,
                context,
                model,
                environment.Properties[member],
                member,
                template);
        }

        return ctor.Invoke(arguments);
    }

    /// <summary>
    /// Evaluates an expression under a model, supplying a value for any term the model has no
    /// interpretation for.
    /// </summary>
    /// <param name="model">Z3 model to evaluate under.</param>
    /// <param name="expr">Term to evaluate. Nullable by necessity - see the remarks.</param>
    /// <returns>The model value of <paramref name="expr"/>.</returns>
    /// <remarks>
    /// <para>
    /// A Z3 model is partial: it assigns values only to the constants the solver actually
    /// needed. Evaluating one it does not interpret hands back the term itself - an
    /// <c>IntExpr</c> rather than an <c>IntNum</c> - and the casts in the marshalling switches
    /// above then fail. The condition is not "no constraint mentions it" but "the model does
    /// not interpret it": a constraint the solver simplifies away, such as x == x, leaves its
    /// symbol uninterpreted just the same.
    /// </para>
    /// <para>
    /// Such a theorem is still satisfiable and its free symbols may take any value, so
    /// completion is enabled and Z3 supplies one. Completion only fills gaps - it never
    /// overrides a value the solver chose - so symbols the model does interpret are
    /// unaffected. See https://github.com/endjin/Z3.Linq/issues/51.
    /// </para>
    /// </remarks>
    private static Expr EvaluateWithCompletion(Model model, Expr expr)
        => model.Eval(expr, completion: true);
}