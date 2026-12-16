using System;
using System.Globalization;
using System.Xml;

namespace GenICam
{
    /// <summary>
    /// Helpers for reading values out of GenICam XML nodes.
    /// </summary>
    internal static class XmlNodeExtensions
    {
        /// <summary>
        /// Gets the text of a node without the whitespace around it.
        /// Some vendors (Hikrobot for example) write every value on its own line, like
        /// &lt;Value&gt;\n  0x00030360\n&lt;/Value&gt;, so the raw InnerText cannot be parsed or used as a node name.
        /// </summary>
        /// <param name="node">The XML node.</param>
        /// <returns>The trimmed text, or an empty string.</returns>
        public static string TrimmedText(this XmlNode node)
        {
            return node?.InnerText?.Trim() ?? string.Empty;
        }

        /// <summary>
        /// Parses a GenICam integer value: decimal, or hex with a 0x prefix (any case).
        /// Surrounding whitespace is ignored.
        /// </summary>
        /// <param name="text">The text to parse.</param>
        /// <param name="fromBase">10, or 16 when the node's Representation is HexNumber (then the 0x prefix is optional).</param>
        /// <returns>The value.</returns>
        public static long ParseInteger(this string text, int fromBase = 10)
        {
            if (text.TryParseInteger(out long value, fromBase))
            {
                return value;
            }

            throw new FormatException($"'{text}' is not a valid GenICam integer");
        }

        /// <summary>
        /// Tries to parse a GenICam integer value: decimal, or hex with a 0x prefix (any case).
        /// </summary>
        /// <param name="text">The text to parse.</param>
        /// <param name="value">The parsed value, or 0.</param>
        /// <param name="fromBase">10, or 16 when the node's Representation is HexNumber (then the 0x prefix is optional).</param>
        /// <returns>True if the text was a valid integer.</returns>
        public static bool TryParseInteger(this string text, out long value, int fromBase = 10)
        {
            value = 0;
            text = text?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }

            bool negative = text[0] == '-';
            string digits = negative || text[0] == '+' ? text.Substring(1) : text;
            bool isHex = fromBase == 16;
            if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                isHex = true;
                digits = digits.Substring(2);
            }

            if (isHex)
            {
                if (!ulong.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong hex))
                {
                    return false;
                }

                value = negative ? -(long)hex : (long)hex;
                return true;
            }

            return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }
    }
}
