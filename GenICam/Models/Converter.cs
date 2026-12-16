using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace GenICam
{
    /// <summary>
    /// Converter class.
    /// </summary>
    public class Converter : IMathematical, IDoubleValue
    {
        private double value;

        /// <summary>
        /// Initializes a new instance of the <see cref="Converter"/> class.
        /// </summary>
        /// <param name="formulaTo">The formula to convert.</param>
        /// <param name="formulaFrom">The formale from convert.</param>
        /// <param name="pValue">The PValue.</param>
        /// <param name="slope">The splope.</param>
        /// <param name="pVariables">The variables.</param>
        public Converter(string formulaTo, string formulaFrom, IPValue pValue, Slope slope, Dictionary<string, IPValue> pVariables = null)
        {
            // Prepare Expression
            FormulaTo = MathParserHelper.PrepareFromula(formulaTo);
            FormulaFrom = MathParserHelper.PrepareFromula(formulaFrom);

            PVariables = pVariables;
            PValue = pValue;
            Slope = slope;
        }

        /// <summary>
        /// Gets the PValue.
        /// </summary>
        public IPValue PValue { get; private set; }

        /// <summary>
        /// Gets or sets the value.
        /// </summary>
        public double Value
        {
            get
            {
                return value;
                // Why this commented code?
                //Answer: the following code has been commented  for the implementation test purposes, it could be uncommented and used or removed later, it depends on the final implementation of GenICam Interface.
                // return ExecuteFormulaFrom();
            }

            set
            {
                this.value = value;
                // Why this commented code?
                //Answer: the following code has been commented  for the implementation test purposes, it could be uncommented and used or removed later, it depends on the final implementation of GenICam Interface.
                // Value = ExecuteFormulaTo();
            }
        }

        private Dictionary<string, IPValue> PVariables { get; set; }

        private string FormulaFrom { get; set; }

        private string FormulaTo { get; set; }

        private Slope Slope { get; set; }

        /// <summary>
        /// Reads the register and runs FormulaFrom. The fraction is dropped (same as before),
        /// use <see cref="GetDoubleValueAsync"/> to keep it.
        /// </summary>
        /// <returns>The value as a long.</returns>
        public async Task<long?> GetValueAsync()
        {
            var result = await GetDoubleValueAsync().ConfigureAwait(false);
            return result is double d ? (long)d : null;
        }

        /// <summary>
        /// Runs FormulaTo on the value and writes the result to the register.
        /// </summary>
        /// <param name="value">The value to set.</param>
        /// <returns>The reply of the write.</returns>
        public Task<IReplyPacket> SetValueAsync(long value)
        {
            return SetDoubleValueAsync(value);
        }

        /// <inheritdoc/>
        public async Task<double?> GetDoubleValueAsync()
        {
            if (PValue is null)
            {
                throw new GenICamException("Converter has no pValue", new NullReferenceException());
            }

            var registerValue = await DoubleValue.ReadAsync(PValue).ConfigureAwait(false);
            if (registerValue is null)
            {
                return null;
            }

            var variables = await ReadVariablesAsync().ConfigureAwait(false);
            variables["TO"] = registerValue.Value;
            var result = Evaluate(FormulaFrom, variables);
            Value = result;
            return result;
        }

        /// <inheritdoc/>
        public async Task<IReplyPacket> SetDoubleValueAsync(double value)
        {
            if (PValue is null)
            {
                throw new GenICamException("Converter has no pValue", new NullReferenceException());
            }

            var variables = await ReadVariablesAsync().ConfigureAwait(false);
            variables["FROM"] = value;
            var registerValue = Evaluate(FormulaTo, variables);
            var reply = await DoubleValue.WriteAsync(PValue, registerValue).ConfigureAwait(false);
            Value = value;
            return reply;
        }

        private async Task<Dictionary<string, double>> ReadVariablesAsync()
        {
            var variables = new Dictionary<string, double>();
            if (PVariables is null)
            {
                return variables;
            }

            foreach (var pVariable in PVariables)
            {
                var variableValue = await DoubleValue.ReadAsync(pVariable.Value).ConfigureAwait(false);
                if (variableValue is null)
                {
                    throw new GenICamException($"Failed to read formula variable {pVariable.Key}", new NullReferenceException());
                }

                variables[pVariable.Key] = variableValue.Value;
            }

            return variables;
        }

        // The formula text is never changed, so every read uses fresh register values
        private static double Evaluate(string formula, Dictionary<string, double> variables)
        {
            try
            {
                return FormulaEvaluator.Evaluate(formula, variables);
            }
            catch (Exception ex)
            {
                throw new GenICamException(message: $"Failed to calculate the given formula {formula}", ex);
            }
        }
    }
}