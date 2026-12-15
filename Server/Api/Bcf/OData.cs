// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using System.Collections;
using System.Globalization;

namespace Gaeco.BcfMaint.Api.Bcf;

/// <summary>
/// The OData v4 subset of BCF API 3.0 (Foundation 1.1, section 1.1): <c>$filter</c> with
/// <c>eq ne gt ge lt le and or not</c>, parentheses, <c>contains/startswith/endswith</c>,
/// <c>field/any(x: x eq 'v')</c> for lists; <c>$orderby</c> with <c>asc/desc</c>; <c>$top</c>, <c>$skip</c>.
/// Items are evaluated as field maps (string, DateTimeOffset, double, bool, list of strings).
/// An unknown field, operator or malformed expression is a 400 (E2).
/// </summary>
public static class OData
{
    public delegate IReadOnlyDictionary<string, object?> FieldMap<in T>(T item);

    public static IReadOnlyList<T> Apply<T>(IEnumerable<T> items, FieldMap<T> fields, IReadOnlySet<string> filterable,
        IReadOnlySet<string> sortable, string? filter, string? orderby, string? top, string? skip, int maxTop)
    {
        var predicate = string.IsNullOrWhiteSpace(filter) ? null : Parse(filter, filterable);
        var rows = items.Select(i => (Item: i, Fields: fields(i)));
        if (predicate is not null)
            rows = rows.Where(r => predicate(r.Fields));

        var list = rows.ToList();
        if (!string.IsNullOrWhiteSpace(orderby))
            list = Order(list, orderby, sortable);

        var skipCount = ParseCount(skip, "$skip") ?? 0;
        var topCount = Math.Min(ParseCount(top, "$top") ?? maxTop, maxTop);
        return [.. list.Skip(skipCount).Take(topCount).Select(r => r.Item)];
    }

    public static Func<IReadOnlyDictionary<string, object?>, bool> Parse(string filter, IReadOnlySet<string> fields)
    {
        var parser = new Parser(Tokenize(filter), fields);
        var expression = parser.ParseOr();
        parser.ExpectEnd();
        return expression;
    }

    private static List<(T Item, IReadOnlyDictionary<string, object?> Fields)> Order<T>(
        List<(T Item, IReadOnlyDictionary<string, object?> Fields)> rows, string orderby, IReadOnlySet<string> sortable)
    {
        IOrderedEnumerable<(T Item, IReadOnlyDictionary<string, object?> Fields)>? ordered = null;
        foreach (var clause in orderby.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = clause.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var field = parts[0];
            if (!sortable.Contains(field))
                throw BcfException.BadRequest($"$orderby: '{field}' cannot be sorted (allowed: {string.Join(", ", sortable)}).");
            var descending = parts.Length > 1 && parts[1].Equals("desc", StringComparison.OrdinalIgnoreCase);
            if (parts.Length > 1 && !descending && !parts[1].Equals("asc", StringComparison.OrdinalIgnoreCase))
                throw BcfException.BadRequest($"$orderby: '{parts[1]}' is neither asc nor desc.");

            Func<(T Item, IReadOnlyDictionary<string, object?> Fields), object?> key = r => SortKey(r.Fields.GetValueOrDefault(field));
            ordered = ordered is null
                ? descending ? rows.OrderByDescending(key, ValueComparer.Instance) : rows.OrderBy(key, ValueComparer.Instance)
                : descending ? ordered.ThenByDescending(key, ValueComparer.Instance) : ordered.ThenBy(key, ValueComparer.Instance);
        }

        return ordered?.ToList() ?? rows;
    }

    private static object? SortKey(object? value) => value is not string && value is IEnumerable<string> list ? list.FirstOrDefault() : value;

    private static int? ParseCount(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
            throw BcfException.BadRequest($"{name} must be a non-negative integer.");
        return count;
    }

    private enum TokenKind
    {
        Identifier,
        String,
        Number,
        DateTime,
        OpenParen,
        CloseParen,
        Comma,
        Colon,
        Slash,
        End,
    }

    private readonly record struct Token(TokenKind Kind, string Text);

    private static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            switch (c)
            {
                case '(':
                    tokens.Add(new Token(TokenKind.OpenParen, "("));
                    i++;
                    continue;
                case ')':
                    tokens.Add(new Token(TokenKind.CloseParen, ")"));
                    i++;
                    continue;
                case ',':
                    tokens.Add(new Token(TokenKind.Comma, ","));
                    i++;
                    continue;
                case ':':
                    tokens.Add(new Token(TokenKind.Colon, ":"));
                    i++;
                    continue;
                case '/':
                    tokens.Add(new Token(TokenKind.Slash, "/"));
                    i++;
                    continue;
                case '\'':
                {
                    var value = new System.Text.StringBuilder();
                    i++;
                    while (true)
                    {
                        if (i >= text.Length)
                            throw BcfException.BadRequest("$filter: unterminated string literal.");
                        if (text[i] == '\'')
                        {
                            if (i + 1 < text.Length && text[i + 1] == '\'')
                            {
                                value.Append('\'');
                                i += 2;
                                continue;
                            }

                            i++;
                            break;
                        }

                        value.Append(text[i++]);
                    }

                    tokens.Add(new Token(TokenKind.String, value.ToString()));
                    continue;
                }
            }

            if (char.IsDigit(c) || c == '-')
            {
                var start = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '-' or ':' or '.' or '+'))
                    i++;
                var literal = text[start..i];
                if (literal.Contains('T') && DateTimeOffset.TryParse(literal, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _))
                    tokens.Add(new Token(TokenKind.DateTime, literal));
                else if (double.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                    tokens.Add(new Token(TokenKind.Number, literal));
                else if (DateTimeOffset.TryParse(literal, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _))
                    tokens.Add(new Token(TokenKind.DateTime, literal));
                else
                    throw BcfException.BadRequest($"$filter: '{literal}' is no valid literal.");
                continue;
            }

            if (char.IsLetter(c) || c == '_' || c == '$')
            {
                var start = i;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '.'))
                    i++;
                tokens.Add(new Token(TokenKind.Identifier, text[start..i]));
                continue;
            }

            throw BcfException.BadRequest($"$filter: unexpected character '{c}'.");
        }

        tokens.Add(new Token(TokenKind.End, string.Empty));
        return tokens;
    }

    private sealed class Parser(List<Token> tokens, IReadOnlySet<string> fields)
    {
        private int _position;

        private Token Current => tokens[_position];

        public Func<IReadOnlyDictionary<string, object?>, bool> ParseOr()
        {
            var left = ParseAnd();
            while (IsKeyword("or"))
            {
                _position++;
                var right = ParseAnd();
                var l = left;
                left = r => l(r) || right(r);
            }

            return left;
        }

        public void ExpectEnd()
        {
            if (Current.Kind != TokenKind.End)
                throw BcfException.BadRequest($"$filter: unexpected '{Current.Text}'.");
        }

        private Func<IReadOnlyDictionary<string, object?>, bool> ParseAnd()
        {
            var left = ParseNot();
            while (IsKeyword("and"))
            {
                _position++;
                var right = ParseNot();
                var l = left;
                left = r => l(r) && right(r);
            }

            return left;
        }

        private Func<IReadOnlyDictionary<string, object?>, bool> ParseNot()
        {
            if (IsKeyword("not"))
            {
                _position++;
                var inner = ParseNot();
                return r => !inner(r);
            }

            return ParsePrimary();
        }

        private Func<IReadOnlyDictionary<string, object?>, bool> ParsePrimary()
        {
            if (Current.Kind == TokenKind.OpenParen)
            {
                _position++;
                var inner = ParseOr();
                Expect(TokenKind.CloseParen);
                return inner;
            }

            var identifier = Expect(TokenKind.Identifier).Text;
            if (identifier is "contains" or "startswith" or "endswith" && Current.Kind == TokenKind.OpenParen)
            {
                _position++;
                var field = Field();
                Expect(TokenKind.Comma);
                var needle = Expect(TokenKind.String).Text;
                Expect(TokenKind.CloseParen);
                return r => Values(r.GetValueOrDefault(field)).Any(v => v is string s && identifier switch
                {
                    "contains" => s.Contains(needle, StringComparison.OrdinalIgnoreCase),
                    "startswith" => s.StartsWith(needle, StringComparison.OrdinalIgnoreCase),
                    _ => s.EndsWith(needle, StringComparison.OrdinalIgnoreCase),
                });
            }

            CheckField(identifier);
            if (Current.Kind == TokenKind.Slash)
            {
                // labels/any(l: l eq 'x')
                _position++;
                var quantifier = Expect(TokenKind.Identifier).Text;
                if (quantifier is not ("any" or "all"))
                    throw BcfException.BadRequest($"$filter: only any/all are supported after '/', not '{quantifier}'.");
                Expect(TokenKind.OpenParen);
                var variable = Expect(TokenKind.Identifier).Text;
                Expect(TokenKind.Colon);
                var lambdaField = Expect(TokenKind.Identifier).Text;
                if (lambdaField != variable)
                    throw BcfException.BadRequest($"$filter: lambda must compare '{variable}'.");
                var (op, literal) = Comparison();
                Expect(TokenKind.CloseParen);
                return quantifier == "any"
                    ? r => Values(r.GetValueOrDefault(identifier)).Any(v => Compare(v, op, literal))
                    : r => Values(r.GetValueOrDefault(identifier)).All(v => Compare(v, op, literal));
            }

            var (comparison, value) = Comparison();
            // A list field compares element-wise (any), as in "type eq 'status_updated'" on events.
            return r =>
            {
                var actual = r.GetValueOrDefault(identifier);
                if (actual is IEnumerable and not string)
                {
                    var items = Values(actual).ToList();
                    return comparison == "ne" ? items.All(v => Compare(v, "ne", value)) : items.Any(v => Compare(v, comparison, value));
                }

                return Compare(actual, comparison, value);
            };
        }

        private (string Op, object? Literal) Comparison()
        {
            var op = Expect(TokenKind.Identifier).Text;
            if (op is not ("eq" or "ne" or "gt" or "ge" or "lt" or "le"))
                throw BcfException.BadRequest($"$filter: unsupported operator '{op}'.");
            var token = Current;
            _position++;
            object? literal = token.Kind switch
            {
                TokenKind.String => token.Text,
                TokenKind.Number => double.Parse(token.Text, CultureInfo.InvariantCulture),
                TokenKind.DateTime => DateTimeOffset.Parse(token.Text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal),
                TokenKind.Identifier when token.Text == "null" => null,
                TokenKind.Identifier when token.Text == "true" => true,
                TokenKind.Identifier when token.Text == "false" => false,
                _ => throw BcfException.BadRequest($"$filter: '{token.Text}' is no literal."),
            };
            return (op, literal);
        }

        private string Field()
        {
            var name = Expect(TokenKind.Identifier).Text;
            CheckField(name);
            return name;
        }

        private void CheckField(string name)
        {
            if (!fields.Contains(name))
                throw BcfException.BadRequest($"$filter: '{name}' cannot be filtered (allowed: {string.Join(", ", fields)}).");
        }

        private bool IsKeyword(string keyword) =>
            Current.Kind == TokenKind.Identifier && Current.Text.Equals(keyword, StringComparison.Ordinal);

        private Token Expect(TokenKind kind)
        {
            var token = Current;
            if (token.Kind != kind)
                throw BcfException.BadRequest($"$filter: expected {kind}, found '{token.Text}'.");
            _position++;
            return token;
        }
    }

    private static IEnumerable<object?> Values(object? value) =>
        value switch
        {
            null => [],
            string s => [s],
            IEnumerable list => list.Cast<object?>(),
            _ => [value],
        };

    private static bool Compare(object? actual, string op, object? literal)
    {
        if (literal is null || actual is null)
        {
            return op switch
            {
                "eq" => actual is null && literal is null,
                "ne" => !(actual is null && literal is null),
                _ => false,
            };
        }

        var order = ValueComparer.Instance.Compare(actual, literal);
        return op switch
        {
            "eq" => order == 0,
            "ne" => order != 0,
            "gt" => order > 0,
            "ge" => order >= 0,
            "lt" => order < 0,
            "le" => order <= 0,
            _ => false,
        };
    }

    /// <summary>Compares dates with dates (string dates are parsed), numbers with numbers, else ordinal strings.</summary>
    private sealed class ValueComparer : IComparer<object?>
    {
        public static readonly ValueComparer Instance = new();

        public int Compare(object? x, object? y)
        {
            if (x is null)
                return y is null ? 0 : -1;
            if (y is null)
                return 1;

            if (AsDate(x) is { } dx && AsDate(y) is { } dy && (x is DateTimeOffset || y is DateTimeOffset))
                return dx.CompareTo(dy);
            if (AsNumber(x) is { } nx && AsNumber(y) is { } ny && (x is double or int || y is double or int))
                return nx.CompareTo(ny);
            if (x is bool bx && y is bool by)
                return bx.CompareTo(by);
            return string.CompareOrdinal(Convert.ToString(x, CultureInfo.InvariantCulture), Convert.ToString(y, CultureInfo.InvariantCulture));
        }

        private static DateTimeOffset? AsDate(object value) =>
            value switch
            {
                DateTimeOffset d => d,
                string s when DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) => parsed,
                _ => null,
            };

        private static double? AsNumber(object value) =>
            value switch
            {
                double d => d,
                int i => i,
                string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => null,
            };
    }
}
