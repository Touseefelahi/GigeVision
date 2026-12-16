using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace GenICam
{
    /// <summary>
    /// The sum of several pValues. Used for registers with more than one pAddress node.
    /// </summary>
    internal sealed class PValueSum : IPValue
    {
        private readonly IReadOnlyList<IPValue> parts;

        /// <summary>
        /// Initializes a new instance of the <see cref="PValueSum"/> class.
        /// </summary>
        /// <param name="parts">The values to add up.</param>
        public PValueSum(IReadOnlyList<IPValue> parts)
        {
            this.parts = parts;
        }

        /// <inheritdoc/>
        public async Task<long?> GetValueAsync()
        {
            long sum = 0;
            foreach (var part in parts)
            {
                sum += await part.GetValueAsync() ?? 0;
            }

            return sum;
        }

        /// <inheritdoc/>
        public Task<IReplyPacket> SetValueAsync(long value)
        {
            throw new GenICamException("An address made of several pAddress nodes is read only", new InvalidOperationException());
        }
    }
}
