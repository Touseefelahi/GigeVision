using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Prism.Commands;

namespace GenICam
{
    /// <summary>
    /// GenICam float implementation.
    /// </summary>
    public class GenFloat : GenCategory, IFloat
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="GenFloat"/> class.
        /// </summary>
        /// <param name="categoryProperties">the category properties.</param>
        /// <param name="min">The minimum value.</param>
        /// <param name="max">The maximum value.</param>
        /// <param name="pMin">The address pointer to min value.</param>
        /// <param name="pMax">The address pointer to max value.</param>
        /// <param name="inc">The increment.</param>
        /// <param name="incMode">The increment mode.</param>
        /// <param name="representation">The representation.</param>
        /// <param name="value">The value.</param>
        /// <param name="unit">The unit.</param>
        /// <param name="pValue">The PValue.</param>
        /// <param name="expressions">The expressions.</param>
        public GenFloat(CategoryProperties categoryProperties, double min, double max, IPValue pMin, IPValue pMax, long inc, IncrementMode incMode, Representation representation, double value, string unit, IPValue pValue)
                : base(categoryProperties, pValue)
        {
            PMax = pMax;
            PMin = pMin;
            Min = min;
            Max = max;
            Inc = inc;
            IncMode = incMode;
            Representation = representation;
            Value = value;
            Unit = unit;
            SetValueCommand = new DelegateCommand<object>(ExecuteSetValueCommand);
            GetValueCommand = new DelegateCommand(ExecuteGetValueCommand);
        }

        /// <summary>
        /// Gets the minimum value.
        /// </summary>
        public double Min { get; private set; }

        /// <summary>
        /// Gets the maximum value.
        /// </summary>
        public double Max { get; private set; }

        /// <summary>
        /// Gets the increment.
        /// </summary>
        public long Inc { get; private set; } = 1;

        /// <summary>
        /// Gets the increment mode.
        /// </summary>
        public IncrementMode? IncMode { get; private set; }

        /// <summary>
        /// Gets the representation.
        /// </summary>
        public Representation Representation { get; private set; }

        /// <summary>
        /// Gets or sets the value.
        /// </summary>
        public double Value { get; set; }

        /// <summary>
        /// Gets the list of valid values.
        /// </summary>
        public List<double> ListOfValidValue { get; private set; }

        /// <summary>
        /// Gets the unit.
        /// </summary>
        public string Unit { get; private set; }

        /// <summary>
        /// Gets the display notation.
        /// </summary>
        public DisplayNotation DisplayNotation { get; private set; }

        /// <summary>
        /// Gets the display precision.
        /// </summary>
        public uint DisplayPrecision { get; private set; }

        /// <summary>
        /// Gets the display alias.
        /// </summary>
        /// <returns>The display alias.</returns>
        /// <exception cref="NotImplementedException">Not yet implemented.</exception>
        public IFloat GetFloatAlias()
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public DisplayNotation GetDisplayNotation()
        {
            return DisplayNotation;
        }

        /// <summary>
        /// Gets the display precision.
        /// </summary>
        /// <returns>The display precision.</returns>
        public uint GetDisplayPrecision()
        {
            return DisplayPrecision;
        }

        /// <inheritdoc/>
        /// <exception cref="NotImplementedException">Not yet implemented.</exception>
        public IEnumeration GetEnumAlias()
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public long? GetIncrement()
        {
            if (IncMode == IncrementMode.fixedIncrement)
            {
                return Inc;
            }

            if (IncMode != null)
            {
                throw new GenICamException(message: $"Unable to get the increment value, Increment mode is {Enum.GetName((IncrementMode)IncMode)}", new InvalidOperationException());
            }

            throw new GenICamException(message: $"Unable to get the increment value, Increment mode is missing", new NullReferenceException());
        }

        /// <inheritdoc/>
        public IncrementMode GetIncrementMode()
        {
            if (IncMode is null)
            {
                throw new GenICamException(message: $"Unable to get the increment mode value, Increment mode is missing", new NullReferenceException());
            }

            return (IncrementMode)IncMode;
        }

        /// <inheritdoc/>
        public IInteger GetIntAlias()
        {
            throw new NotImplementedException();
        }

        /// <inheritdoc/>
        public List<double> GetListOfValidValue()
        {
            if (IncMode == IncrementMode.listIncrement)
            {
                return ListOfValidValue;
            }

            if (IncMode != null)
            {
                throw new GenICamException(message: $"Unable to get the valid values list, Increment mode is {Enum.GetName((IncrementMode)IncMode)}", new InvalidOperationException());
            }

            throw new GenICamException(message: $"Unable to get the increment value, Increment mode is missing", new NullReferenceException());
        }

        /// <inheritdoc/>
        /// <exception cref="NotImplementedException">Not yet implemented.</exception>
        public async Task<double> GetMaxAsync()
        {
            if (PMax is not null)
            {
                return await ReadDoubleAsync(PMax).ConfigureAwait(false) ?? Max;
            }

            return Max;
        }

        /// <inheritdoc/>
        /// <exception cref="NotImplementedException">Not yet implemented.</exception>
        public async Task<double> GetMinAsync()
        {
            if (PMin is not null)
            {
                return await ReadDoubleAsync(PMin).ConfigureAwait(false) ?? Min;
            }

            return Min;
        }

        /// <inheritdoc/>
        public Representation GetRepresentation()
        {
            return Representation;
        }

        /// <inheritdoc/>
        /// <exception cref="NotImplementedException">Not yet implemented.</exception>
        public string GetUnit()
        {
            return Unit;
        }

        /// <inheritdoc/>
        public async Task<long?> GetValueAsync()
        {
            if (PValue is not null)
            {
                    var value = await GetFloatValueAsync().ConfigureAwait(false);
                    return value is double d ? (long)Math.Round(d) : null;
            }

            throw new GenICamException(message: $"Unable to set the value, missing register reference", new MissingFieldException());
        }

        /// <inheritdoc/>
        public async Task<IReplyPacket> SetValueAsync(long value)
        {
            return await SetFloatValueAsync(value).ConfigureAwait(false);
        }

        /// <summary>
        /// Imposes a maximum.
        /// </summary>
        /// <param name="max">The maximum.</param>
        public void ImposeMax(double max)
        {
            Max = max;
        }

        /// <summary>
        /// Imposes a minimum.
        /// </summary>
        /// <param name="min">The minimum.</param>
        public void ImposeMin(double min)
        {
            Min = min;
        }

        /// <inheritdoc/>
        /// <exception cref="NotImplementedException">Not yet implemented.</exception>
        Task<double?> IFloat.GetValueAsync()
        {
            return GetFloatValueAsync();
        }

        /// <summary>
        /// Reads the value as a floating point number (FloatReg, nested Float or integer based nodes)
        /// </summary>
        /// <returns>The value, null when it could not be read.</returns>
        public async Task<double?> GetFloatValueAsync()
        {
            if (PValue is null)
            {
                throw new GenICamException(message: $"Unable to get the value, missing register reference", new MissingFieldException());
            }

            var value = await ReadDoubleAsync(PValue).ConfigureAwait(false);
            if (value is double d)
            {
                Value = d;
            }

            return value;
        }

        /// <summary>
        /// Writes a floating point value
        /// </summary>
        /// <param name="value">The value.</param>
        /// <returns>The reply of the device.</returns>
        public async Task<IReplyPacket> SetFloatValueAsync(double value)
        {
            switch (PValue)
            {
                case GenFloatReg floatReg:
                    return await floatReg.SetDoubleAsync(value).ConfigureAwait(false);
                case GenFloat genFloat:
                    return await genFloat.SetFloatValueAsync(value).ConfigureAwait(false);
                case IPValue pValue:
                    return await pValue.SetValueAsync((long)Math.Round(value)).ConfigureAwait(false);
                default:
                    throw new GenICamException(message: $"Unable to set the value, missing register reference", new MissingFieldException());
            }
        }

        private static async Task<double?> ReadDoubleAsync(IPValue pValue)
        {
            switch (pValue)
            {
                case GenFloatReg floatReg:
                    return await floatReg.GetDoubleAsync().ConfigureAwait(false);
                case GenFloat genFloat:
                    return await genFloat.GetFloatValueAsync().ConfigureAwait(false);
                default:
                    return await pValue.GetValueAsync().ConfigureAwait(false);
            }
        }

        /// <inheritdoc/>
        /// <exception cref="NotImplementedException">Not yet implemented.</exception>
        public Task SetValueAsync(double value)
        {
            return SetFloatValueAsync(value);
        }

        /// <inheritdoc/>
        /// <exception cref="NotImplementedException">Not yet implemented.</exception>
        long IFloat.GetDisplayPrecision()
        {
            return DisplayPrecision;
        }

        /// <inheritdoc/>
        /// <exception cref="NotImplementedException">Not yet implemented.</exception>
        public Task ImposeMinAsync(long min)
        {
            ImposeMin(min);
            return Task.CompletedTask;
        }

        /// <inheritdoc/>
        /// <exception cref="NotImplementedException">Not yet implemented.</exception>
        public Task ImposeMaxAsync(long max)
        {
            ImposeMax(max);
            return Task.CompletedTask;
        }

        private async void ExecuteSetValueCommand(object value)
        {
            try
            {
                await SetFloatValueAsync(Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture));
                ExecuteGetValueCommand();
            }
            catch (Exception ex)
            {
                //ToDo: display exception.
            }
        }

        private async void ExecuteGetValueCommand()
        {
            try
            {
                await GetFloatValueAsync();
                RaisePropertyChanged(nameof(Value));
            }
            catch (Exception ex)
            {
                //ToDo: display exception.
            }
        }
    }
}