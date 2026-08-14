namespace Hell.Backend.Services;

public enum TokenKind
{
    String,
    Comment,
    Identifier,
    Number,
    Symbol
}

public record Token(TokenKind Kind, string Value, int Start, int End);

public record Tokenized(List<Token> Tokens, List<string> PrecedingWs);

public record LooseMatchResult(int Start, int End);

public static class LooseMatchService
{
    private static bool IsWhitespace(char ch) =>
        ch is ' ' or '\t' or '\n' or '\r';

    private static bool IsIdentStart(char ch) =>
        (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || ch == '_' || ch == '$' || ch == '@';

    private static bool IsIdentCont(char ch) =>
        IsIdentStart(ch) || (ch >= '0' && ch <= '9');

    private static bool IsDigit(char ch) =>
        ch >= '0' && ch <= '9';

    public static Tokenized Tokenize(string source)
    {
        var tokens = new List<Token>();
        var precedingWs = new List<string>();
        int pos = 0;
        int lastEnd = 0;
        int len = source.Length;

        void Push(TokenKind kind, string value, int start, int end)
        {
            tokens.Add(new Token(kind, value, start, end));
            precedingWs.Add(source[lastEnd..start]);
            lastEnd = end;
        }

        void SkipWs()
        {
            while (pos < len && IsWhitespace(source[pos])) pos++;
        }

        void TokenizeString()
        {
            int quotePos = pos;
            char quote = source[pos];
            pos++;
            while (pos < len)
            {
                char c = source[pos];
                if (c == '\\' && pos + 1 < len)
                {
                    pos += 2;
                }
                else if (c == quote)
                {
                    pos++;
                    break;
                }
                else
                {
                    pos++;
                }
            }
            Push(TokenKind.String, source[quotePos..pos], quotePos, pos);
        }

        void TokenizeTemplateLiteral()
        {
            int chunkStart = pos;
            pos++;
            while (pos < len)
            {
                char c = source[pos];
                if (c == '\\' && pos + 1 < len)
                {
                    pos += 2;
                }
                else if (c == '`')
                {
                    pos++;
                    Push(TokenKind.String, source[chunkStart..pos], chunkStart, pos);
                    return;
                }
                else if (c == '$' && pos + 1 < len && source[pos + 1] == '{')
                {
                    int chunkEnd = pos + 2;
                    Push(TokenKind.String, source[chunkStart..chunkEnd], chunkStart, chunkEnd);
                    pos = chunkEnd;
                    TokenizeRegion(true);
                    if (pos < len && source[pos] == '}')
                    {
                        int closeStart = pos;
                        pos++;
                        Push(TokenKind.Symbol, "}", closeStart, pos);
                    }
                    chunkStart = pos;
                }
                else
                {
                    pos++;
                }
            }
            if (pos > chunkStart)
            {
                Push(TokenKind.String, source[chunkStart..pos], chunkStart, pos);
            }
        }

        void TokenizeFString(int prefixStart, bool isRaw)
        {
            char quote = source[pos];
            int chunkStart = prefixStart;
            pos++;
            while (pos < len)
            {
                char c = source[pos];
                if (!isRaw && c == '\\' && pos + 1 < len)
                {
                    pos += 2;
                }
                else if (c == quote)
                {
                    pos++;
                    Push(TokenKind.String, source[chunkStart..pos], chunkStart, pos);
                    return;
                }
                else if (c == '{' && !(pos + 1 < len && source[pos + 1] == '{'))
                {
                    int chunkEnd = pos + 1;
                    Push(TokenKind.String, source[chunkStart..chunkEnd], chunkStart, chunkEnd);
                    pos = chunkEnd;
                    TokenizeRegion(true);
                    if (pos < len && source[pos] == '}')
                    {
                        int closeStart = pos;
                        pos++;
                        Push(TokenKind.Symbol, "}", closeStart, pos);
                    }
                    chunkStart = pos;
                }
                else if (c == '{' && pos + 1 < len && source[pos + 1] == '{')
                {
                    pos += 2;
                }
                else if (c == '}' && pos + 1 < len && source[pos + 1] == '}')
                {
                    pos += 2;
                }
                else
                {
                    pos++;
                }
            }
            if (pos > chunkStart)
            {
                Push(TokenKind.String, source[chunkStart..pos], chunkStart, pos);
            }
        }

        void TokenizeRegion(bool stopAtCloseBrace)
        {
            int braceDepth = 0;
            while (pos < len)
            {
                SkipWs();
                if (pos >= len) break;
                char ch = source[pos];
                if (stopAtCloseBrace && ch == '}' && braceDepth == 0) break;

                int start = pos;

                if (ch == '"' || ch == '\'')
                {
                    TokenizeString();
                }
                else if (ch == '`')
                {
                    TokenizeTemplateLiteral();
                }
                else if (ch == '/' && pos + 1 < len && source[pos + 1] == '/')
                {
                    pos += 2;
                    while (pos < len && source[pos] != '\n') pos++;
                    Push(TokenKind.Comment, source[start..pos], start, pos);
                }
                else if (ch == '/' && pos + 1 < len && source[pos + 1] == '*')
                {
                    pos += 2;
                    while (pos < len)
                    {
                        if (source[pos] == '*' && pos + 1 < len && source[pos + 1] == '/')
                        {
                            pos += 2;
                            break;
                        }
                        pos++;
                    }
                    Push(TokenKind.Comment, source[start..pos], start, pos);
                }
                else if (IsIdentStart(ch))
                {
                    pos++;
                    while (pos < len && IsIdentCont(source[pos])) pos++;
                    string identValue = source[start..pos];
                    string lowerIdent = identValue.ToLowerInvariant();
                    if ((lowerIdent == "f" || lowerIdent == "rf" || lowerIdent == "fr") &&
                        pos < len &&
                        (source[pos] == '"' || source[pos] == '\''))
                    {
                        bool isRaw = lowerIdent is "rf" or "fr";
                        TokenizeFString(start, isRaw);
                    }
                    else
                    {
                        Push(TokenKind.Identifier, identValue, start, pos);
                    }
                }
                else if (IsDigit(ch) || (ch == '.' && pos + 1 < len && IsDigit(source[pos + 1])))
                {
                    while (pos < len && IsDigit(source[pos])) pos++;
                    if (pos < len && source[pos] == '.')
                    {
                        pos++;
                        while (pos < len && IsDigit(source[pos])) pos++;
                    }
                    Push(TokenKind.Number, source[start..pos], start, pos);
                }
                else if (ch == '{')
                {
                    braceDepth++;
                    pos++;
                    Push(TokenKind.Symbol, "{", start, pos);
                }
                else if (ch == '}')
                {
                    braceDepth--;
                    pos++;
                    Push(TokenKind.Symbol, "}", start, pos);
                }
                else
                {
                    pos++;
                    Push(TokenKind.Symbol, ch.ToString(), start, pos);
                }
            }
        }

        TokenizeRegion(false);

        return new Tokenized(tokens, precedingWs);
    }

    private static bool RequiresWhitespaceBetween(Token a, Token b) =>
        (a.Kind is TokenKind.Identifier or TokenKind.Number) &&
        (b.Kind is TokenKind.Identifier or TokenKind.Number);

    private static bool MatchesAt(Tokenized file, Tokenized old, int offset)
    {
        for (int j = 0; j < old.Tokens.Count; j++)
        {
            Token ft = file.Tokens[offset + j];
            Token ot = old.Tokens[j];

            if (ft.Kind != ot.Kind) return false;
            if (ft.Value != ot.Value) return false;

            if (j > 0)
            {
                Token prevFt = file.Tokens[offset + j - 1];
                string ws = file.PrecedingWs[offset + j];
                if (RequiresWhitespaceBetween(prevFt, ft) && ws.Length == 0)
                {
                    return false;
                }
            }
        }
        return true;
    }

    public static LooseMatchResult? FindLooseMatch(string fileContent, string oldCode)
    {
        Tokenized file = Tokenize(fileContent);
        Tokenized old = Tokenize(oldCode);

        if (old.Tokens.Count == 0) return null;
        if (old.Tokens.Count > file.Tokens.Count) return null;

        for (int i = 0; i <= file.Tokens.Count - old.Tokens.Count; i++)
        {
            if (MatchesAt(file, old, i))
            {
                return new LooseMatchResult(
                    file.Tokens[i].Start,
                    file.Tokens[i + old.Tokens.Count - 1].End
                );
            }
        }

        return null;
    }
}