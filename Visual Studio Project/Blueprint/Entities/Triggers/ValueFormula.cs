// Copyright (c) 2026 Nikolaos Siatras
// SPDX-License-Identifier: MIT

using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;

namespace Blueprint.Entities.Triggers
{
    /// <summary>A scalar input on the maintained row or one of its direct references.</summary>
    internal sealed record ValueInput(PropertyInfo? Navigation, PropertyInfo Property);

    /// <summary>Validates a stored decimal formula and resolves its mapped inputs for SQL generation.</summary>
    internal sealed class ValueFormula
    {
        private readonly LambdaExpression fFormula;

        /// <summary>Validates the formula and records the properties that supply the inputs.</summary>
        /// <param name="name">The name of the trigger that maintains the result.</param>
        /// <param name="entity">The entity that stores the result.</param>
        /// <param name="target">The property that stores the result.</param>
        /// <param name="formula">The expression that computes the stored value.</param>
        internal ValueFormula(string name, Type entity, string target, LambdaExpression formula)
        {
            Name = name;
            Entity = entity;
            Target = target;
            fFormula = formula;
            HashSet<ValueInput> inputs = new HashSet<ValueInput>();
            Translate(CollectInput);
            Inputs = inputs.ToArray();

            string CollectInput(ValueInput input)
            {
                if ((input.Navigation?.PropertyType ?? entity) == entity && input.Property.Name == target)
                {
                    throw new ArgumentException($"MaintainValue formula '{name}' cannot use its own stored result.", nameof(formula));
                }
                inputs.Add(input);
                return input.Property.Name;
            }
        }

        /// <summary>Renders the validated arithmetic with physical column references supplied by the provider.</summary>
        internal string Translate(Func<ValueInput, string> column)
        {
            return Translate(fFormula.Body, column);
        }

        private string Translate(Expression expression, Func<ValueInput, string> column)
        {
            switch (expression)
            {
                case UnaryExpression { NodeType: ExpressionType.Convert } lift when Nullable.GetUnderlyingType(lift.Type) == lift.Operand.Type:
                    return Translate(lift.Operand, column);
                case ConstantExpression { Value: decimal number }:
                    return number.ToString("0.0###########################", CultureInfo.InvariantCulture);
                case MemberExpression { Member: PropertyInfo property } member when property.PropertyType == typeof(decimal) || property.PropertyType == typeof(decimal?):
                    if (member.Expression == fFormula.Parameters[0])
                    {
                        return column(new ValueInput(null, property));
                    }
                    if (member.Expression is MemberExpression { Member: PropertyInfo reference } navigation &&
                        navigation.Expression == fFormula.Parameters[0] && typeof(BlueprintEntity).IsAssignableFrom(reference.PropertyType))
                    {
                        return column(new ValueInput(reference, property));
                    }
                    break;
                case BinaryExpression binary:
                    string operation = binary.NodeType switch
                    {
                        ExpressionType.Add => "+",
                        ExpressionType.Subtract => "-",
                        ExpressionType.Multiply => "*",
                        ExpressionType.Divide => "/",
                        _ => throw new ArgumentException($"Unsupported operator in MaintainValue '{Name}': {binary.NodeType}.")
                    };
                    return $"({Translate(binary.Left, column)} {operation} {Translate(binary.Right, column)})";
            }
            throw new ArgumentException($"Unsupported expression in MaintainValue '{Name}': {expression}.");
        }

        internal string Name { get; }
        internal Type Entity { get; }
        internal string Target { get; }
        internal IReadOnlyList<ValueInput> Inputs { get; }
    }
}
