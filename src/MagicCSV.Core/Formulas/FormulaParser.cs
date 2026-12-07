namespace MagicCSV.Core.Formulas;

/// <summary>A parsed formula expression.</summary>
public abstract record FormulaNode;

public sealed record LiteralNode(FormulaValue Value) : FormulaNode;

public sealed record CellNode(CellAddress Address) : FormulaNode;

/// <summary>A block of cells (A1:B3) or whole columns (A:C, with Row = -1).</summary>
public sealed record RangeNode(CellAddress From, CellAddress To) : FormulaNode;

public sealed record NameNode(string Name) : FormulaNode;

public sealed record UnaryNode(string Operator, FormulaNode Operand) : FormulaNode;

public sealed record BinaryNode(string Operator, FormulaNode Left, FormulaNode Right) : FormulaNode;

public sealed record FunctionNode(string Name, IReadOnlyList<FormulaNode> Arguments) : FormulaNode;

/// <summary>
/// Recursive-descent parser for Excel formula syntax. Precedence, lowest first:
/// comparison (= &lt;&gt; &lt; &gt; &lt;= &gt;=), &amp;, + -, * /, ^, unary + -, postfix %.
/// </summary>
public sealed class FormulaParser
{
    private const int MaxNesting = 100;

    private readonly List<Token> _tokens;
    private int _pos;
    private int _depth;

    private FormulaParser(List<Token> tokens) => _tokens = tokens;

    /// <summary>Parses formula text with or without the leading '='. Throws <see cref="FormulaSyntaxException"/>.</summary>
    public static FormulaNode Parse(string formula)
    {
        var body = formula.StartsWith('=') ? formula[1..] : formula;
        var parser = new FormulaParser(FormulaLexer.Tokenize(body));
        if (parser.Peek.Kind == TokenKind.End)
            throw new FormulaSyntaxException("The formula is empty", 0);
        var node = parser.ParseComparison();
        if (parser.Peek.Kind != TokenKind.End)
            throw new FormulaSyntaxException($"Unexpected '{parser.Peek.Text}'", parser.Peek.Start);
        return node;
    }

    private Token Peek => _tokens[_pos];

    private Token Next() => _tokens[_pos++];

    private bool IsOperator(params string[] ops) => Peek.Kind == TokenKind.Operator && ops.Contains(Peek.Text);

    private FormulaNode ParseComparison()
    {
        var left = ParseConcat();
        while (IsOperator("=", "<>", "<", ">", "<=", ">="))
        {
            var op = Next().Text;
            left = new BinaryNode(op, left, ParseConcat());
        }
        return left;
    }

    private FormulaNode ParseConcat()
    {
        var left = ParseAdditive();
        while (IsOperator("&"))
        {
            Next();
            left = new BinaryNode("&", left, ParseAdditive());
        }
        return left;
    }

    private FormulaNode ParseAdditive()
    {
        var left = ParseMultiplicative();
        while (IsOperator("+", "-"))
        {
            var op = Next().Text;
            left = new BinaryNode(op, left, ParseMultiplicative());
        }
        return left;
    }

    private FormulaNode ParseMultiplicative()
    {
        var left = ParsePower();
        while (IsOperator("*", "/"))
        {
            var op = Next().Text;
            left = new BinaryNode(op, left, ParsePower());
        }
        return left;
    }

    private FormulaNode ParsePower()
    {
        var left = ParseUnary();
        while (IsOperator("^"))
        {
            Next();
            left = new BinaryNode("^", left, ParseUnary());
        }
        return left;
    }

    private FormulaNode ParseUnary()
    {
        if (IsOperator("-", "+"))
        {
            var op = Next().Text;
            Enter();
            var operand = ParseUnary();
            _depth--;
            return op == "-" ? new UnaryNode("-", operand) : operand;
        }
        return ParsePostfix();
    }

    private FormulaNode ParsePostfix()
    {
        var node = ParsePrimary();
        while (IsOperator("%"))
        {
            Next();
            node = new UnaryNode("%", node);
        }
        return node;
    }

    private FormulaNode ParsePrimary()
    {
        var token = Next();
        switch (token.Kind)
        {
            case TokenKind.Number:
                return new LiteralNode(FormulaValue.FromNumber(token.Number));
            case TokenKind.String:
                return new LiteralNode(FormulaValue.FromText(token.Text));
            case TokenKind.Boolean:
                return new LiteralNode(FormulaValue.FromBool(token.Number != 0));
            case TokenKind.Error:
                return new LiteralNode(FormulaValue.Error(token.Text));
            case TokenKind.Cell:
                return new CellNode(token.From);
            case TokenKind.Range:
            case TokenKind.ColumnRange:
                return new RangeNode(token.From, token.To);
            case TokenKind.Name:
                return new NameNode(token.Text);
            case TokenKind.LeftParen:
            {
                Enter();
                var inner = ParseComparison();
                Expect(TokenKind.RightParen, "Missing ')'");
                _depth--;
                return inner;
            }
            case TokenKind.Function:
                return ParseFunction(token);
            case TokenKind.End:
                throw new FormulaSyntaxException("The formula ends too early", token.Start);
            default:
                throw new FormulaSyntaxException($"Unexpected '{token.Text}'", token.Start);
        }
    }

    private FormulaNode ParseFunction(Token name)
    {
        Expect(TokenKind.LeftParen, "Missing '('");
        Enter();
        var args = new List<FormulaNode>();
        if (Peek.Kind == TokenKind.RightParen)
        {
            Next();
        }
        else
        {
            while (true)
            {
                // Empty arguments (e.g. TEXTJOIN(",",,A1:A3)) count as blank.
                if (Peek.Kind is TokenKind.Comma or TokenKind.RightParen)
                    args.Add(new LiteralNode(FormulaValue.Blank));
                else
                    args.Add(ParseComparison());

                if (Peek.Kind == TokenKind.Comma) { Next(); continue; }
                Expect(TokenKind.RightParen, $"Missing ')' after the arguments of {name.Text}");
                break;
            }
        }
        _depth--;
        return new FunctionNode(name.Text, args);
    }

    private void Expect(TokenKind kind, string message)
    {
        if (Peek.Kind != kind) throw new FormulaSyntaxException(message, Peek.Start);
        Next();
    }

    private void Enter()
    {
        if (++_depth > MaxNesting) throw new FormulaSyntaxException("The formula is nested too deeply", Peek.Start);
    }
}
