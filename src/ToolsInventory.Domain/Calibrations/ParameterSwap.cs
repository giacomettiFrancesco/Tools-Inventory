using System.Linq.Expressions;

namespace ToolsInventory.Domain.Calibrations;

/// <summary>Composes expressions by replacing a parameter with another expression.</summary>
public static class ParameterSwap
{
    public static Expression In(Expression body, ParameterExpression parameter, Expression replacement) =>
        new Visitor(parameter, replacement).Visit(body);

    /// <summary>Builds <c>x => outer(inner(x))</c> without invoking a delegate, so EF Core can translate it.</summary>
    public static Expression<Func<TSource, TResult>> Compose<TSource, TMiddle, TResult>(
        Expression<Func<TSource, TMiddle>> inner, Expression<Func<TMiddle, TResult>> outer)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(outer);
        return Expression.Lambda<Func<TSource, TResult>>(In(outer.Body, outer.Parameters[0], inner.Body), inner.Parameters);
    }

    private sealed class Visitor(ParameterExpression parameter, Expression replacement) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            node == parameter ? replacement : node;
    }
}
