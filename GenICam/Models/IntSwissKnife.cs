using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml;

namespace GenICam
{
    /// <summary>
    /// this is a mathematical class for register parameter computations.
    /// </summary>
    public class IntSwissKnife : IMathematical, IDoubleValue
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="IntSwissKnife"/> class.
        /// </summary>
        /// <param name="formula">The formula to evaluate.</param>
        /// <param name="pVaribles">The variables.</param>
        /// <param name="constants">The contants.</param>
        /// <param name="expressions">The expression.</param>
        public IntSwissKnife(string formula, Dictionary<string, IPValue> pVaribles, Dictionary<string, double> constants = null, Dictionary<string, string> expressions = null)
        {
            PVariables = pVaribles;
            Formula = formula;
            Constants = constants;
            Expressions = expressions;

            // Whitespace has no meaning in GenICam formulas
            Formula = Formula.Replace(" ", string.Empty);
        }

        /// <summary>
        /// Gets the formula result.
        /// </summary>
        public double Value { get; private set; }

        /// <summary>
        /// Gets or sets SwisKinfe Variable parameters.
        /// </summary>
        private Dictionary<string, IPValue> PVariables { get; set; }

        /// <summary>
        /// Gets or sets the SwisKinfe constants values.
        /// </summary>
        private Dictionary<string, double> Constants { get; set; }

        /// <summary>
        /// Gets or sets the SwisKinfe expressions.
        /// </summary>
        private Dictionary<string, string> Expressions { get; set; }

        /// <summary>
        /// Gets or sets the formula expression.
        /// </summary>
        private string Formula { get; set; }

        /// <summary>
        /// Runs the formula with fresh variable values. The fraction is dropped, use
        /// <see cref="GetDoubleValueAsync"/> for a SwissKnife that gives a float.
        /// </summary>
        /// <returns>The result as a long.</returns>
        public async Task<long?> GetValueAsync()
        {
            var result = await GetDoubleValueAsync().ConfigureAwait(false);
            return result is double d ? (long)d : null;
        }

        /// <summary>
        /// A SwissKnife is read only.
        /// </summary>
        /// <param name="value">The value to set.</param>
        /// <returns>Never returns.</returns>
        /// <exception cref="NotSupportedException">Always.</exception>
        public Task<IReplyPacket> SetValueAsync(long value)
        {
            throw new NotSupportedException("A SwissKnife is read only");
        }

        /// <inheritdoc/>
        public async Task<double?> GetDoubleValueAsync()
        {
            var result = await ExecuteFormula().ConfigureAwait(false);
            Value = result;
            return result;
        }

        /// <inheritdoc/>
        /// <exception cref="NotSupportedException">Always, a SwissKnife is read only.</exception>
        public Task<IReplyPacket> SetDoubleValueAsync(double value)
        {
            throw new NotSupportedException("A SwissKnife is read only");
        }

        /// <summary>
        /// Calculates the formula. Variables, constants and expressions are passed to the evaluator
        /// by name, the formula text itself is never changed.
        /// </summary>
        /// <returns>The result.</returns>
        private async Task<double> ExecuteFormula()
        {
            try
            {
                var variables = new Dictionary<string, double>();
                if (PVariables != null)
                {
                    foreach (var pVariable in PVariables)
                    {
                        var value = await DoubleValue.ReadAsync(pVariable.Value).ConfigureAwait(false);
                        if (value is null)
                        {
                            throw new GenICamException($"Failed to read formula variable {pVariable.Key}", new NullReferenceException());
                        }

                        variables[pVariable.Key] = value.Value;
                    }
                }

                if (Constants != null)
                {
                    foreach (var constant in Constants)
                    {
                        variables[constant.Key] = constant.Value;
                    }
                }

                // Expressions can use variables, constants and earlier expressions
                if (Expressions != null)
                {
                    foreach (var expression in Expressions)
                    {
                        variables[expression.Key] = FormulaEvaluator.Evaluate(expression.Value, variables);
                    }
                }

                return FormulaEvaluator.Evaluate(Formula, variables);
            }
            catch (Exception ex) when (ex is not GenICamException)
            {
                throw new GenICamException(message: $"Failed to calculate the given formula {Formula}", ex);
            }
        }
    }
}