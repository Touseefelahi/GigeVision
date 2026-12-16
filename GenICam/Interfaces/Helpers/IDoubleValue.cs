using System.Threading.Tasks;

namespace GenICam
{
    /// <summary>
    /// A value node that can be read and written as a floating point number.
    /// Float, FloatReg, Converter and SwissKnife nodes implement it, so a value like
    /// ExposureTime = 1234.5 us keeps its fraction instead of being rounded to a long.
    /// </summary>
    /// <remarks>Based on the idea in PR #135 by onitgroup.</remarks>
    public interface IDoubleValue
    {
        /// <summary>
        /// Reads the value as a double.
        /// </summary>
        /// <returns>The value, or null when the device did not answer.</returns>
        Task<double?> GetDoubleValueAsync();

        /// <summary>
        /// Writes the value as a double.
        /// </summary>
        /// <param name="value">The value to write.</param>
        /// <returns>The reply of the last write.</returns>
        Task<IReplyPacket> SetDoubleValueAsync(double value);
    }

    /// <summary>
    /// Helpers to read and write any <see cref="IPValue"/> as a double.
    /// </summary>
    public static class DoubleValue
    {
        /// <summary>
        /// Reads a value node as a double. Uses <see cref="IDoubleValue"/> when the node has it,
        /// otherwise the integer value.
        /// </summary>
        public static async Task<double?> ReadAsync(IPValue pValue)
        {
            if (pValue is null)
            {
                return null;
            }

            if (pValue is IDoubleValue doubleValue)
            {
                return await doubleValue.GetDoubleValueAsync().ConfigureAwait(false);
            }

            return await pValue.GetValueAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Writes a double to a value node. Integer nodes get the value rounded to the nearest whole number.
        /// </summary>
        public static Task<IReplyPacket> WriteAsync(IPValue pValue, double value)
        {
            if (pValue is IDoubleValue doubleValue)
            {
                return doubleValue.SetDoubleValueAsync(value);
            }

            return pValue.SetValueAsync((long)System.Math.Round(value, System.MidpointRounding.AwayFromZero));
        }
    }
}
