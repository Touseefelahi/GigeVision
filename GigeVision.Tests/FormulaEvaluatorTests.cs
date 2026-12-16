using GenICam;
using Xunit;

namespace GigeVision.Tests;

public class FormulaEvaluatorTests
{
    [Theory]
    [InlineData("1+2*3", 7)]
    [InlineData("(1+2)*3", 9)]
    [InlineData("10-4-3", 3)]
    [InlineData("2**3**2", 512)]
    [InlineData("-2**2", 4)]
    [InlineData("7%4", 3)]
    [InlineData("7/2", 3.5)]
    [InlineData("0x10+0X0f", 31)]
    [InlineData("1.5e3", 1500)]
    [InlineData("2.5E-1*4", 1)]
    [InlineData("1<<4", 16)]
    [InlineData("0x100>>4", 16)]
    [InlineData("0xF0&0x3C", 0x30)]
    [InlineData("0xF0|0x0F", 0xFF)]
    [InlineData("0xFF^0x0F", 0xF0)]
    [InlineData("~0&0xFF", 0xFF)]
    [InlineData("3=3", 1)]
    [InlineData("3<>3", 0)]
    [InlineData("2<3", 1)]
    [InlineData("2<=2", 1)]
    [InlineData("3>=4", 0)]
    [InlineData("3>2", 1)]
    [InlineData("1&&0", 0)]
    [InlineData("1||0", 1)]
    [InlineData("!0", 1)]
    [InlineData("1+2=3&&4>3", 1)]
    [InlineData("1|2=2", 1)]          // = binds tighter than |
    [InlineData("1+1<<2", 8)]         // + binds tighter than <<
    [InlineData("ABS(-3)+SQRT(16)+FLOOR(2.7)+CEIL(2.1)+ROUND(2.5)+TRUNC(-1.7)+SGN(-9)+NEG(1)", 3 + 4 + 2 + 3 + 3 - 1 - 1 - 1)]
    [InlineData("LG(1000)+LN(E)", 4)]
    [InlineData("SIN(0)+COS(0)", 1)]
    [InlineData("1 < < 3", 8)]        // operators split by spaces (older formatting code)
    [InlineData("( 16 = 0 ) ? 1 : ( ( 0 = 1 ) ? 2 : ( ( 16 = 16 ) ? 6 : 8 ) )", 6)]
    public void EvaluatesGenICamOperators(string formula, double expected)
    {
        Assert.Equal(expected, FormulaEvaluator.Evaluate(formula), 9);
    }

    [Fact]
    public void TernaryIsRightAssociativeAndLazy()
    {
        Assert.Equal(2, FormulaEvaluator.Evaluate("0?1:1?2:3"));
        // the branch not taken would divide by zero in integer arithmetic
        Assert.Equal(5, FormulaEvaluator.Evaluate("(0=1)?(7%0):5"));
    }

    [Fact]
    public void CognexPixelFormatConverter()
    {
        const string to = "(FROM = 0x01080001)?(1):((FROM = 0x01100003)?(3):((FROM = 0x010C0006)?(6):(0xffffffff)))";
        Assert.Equal(3, FormulaEvaluator.Evaluate(to.Replace("FROM", "0x01100003")));
        Assert.Equal(0xffffffff, FormulaEvaluator.Evaluate(to.Replace("FROM", "0x02180014")));
    }

    [Fact]
    public void BaslerStyleMaskAndShift()
    {
        // typical SwissKnife: pick a bit field out of a register value
        Assert.Equal(5, FormulaEvaluator.Evaluate("(0x00500000 & 0x00F00000) >> 20"));
        // 64 bit unsigned values keep their bit pattern for bit operations
        Assert.Equal(0xFF, FormulaEvaluator.Evaluate("0xFFFFFFFFFFFFFFFF & 0xFF"));
    }

    [Fact]
    public void Variables()
    {
        var values = new Dictionary<string, double> { ["FROM"] = 1000, ["TIMEBASE"] = 20 };
        Assert.Equal(50, FormulaEvaluator.Evaluate("FROM / TIMEBASE", values));
    }

    [Theory]
    [InlineData("1+")]
    [InlineData("(1")]
    [InlineData("1)")]
    [InlineData("FOO(1)")]
    [InlineData("UNKNOWN")]
    [InlineData("1?2")]
    public void RejectsBadFormulas(string formula)
    {
        Assert.Throws<GenICamException>(() => FormulaEvaluator.Evaluate(formula));
    }

    [Fact]
    public void MathParserHelperUsesTheEvaluator()
    {
        Assert.Equal(6, MathParserHelper.CalculateExpression("(16=0)? 1: ( (0=1)?2:((0=2)? 3 :( (0=4)?4:((0=8)?5:((16=16)?6:((0=32)?7:8))))))"));
    }
}
