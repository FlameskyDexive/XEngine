// This file is part of the XEngine Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System;
using System.Collections.Generic;
using System.Globalization;

using XEngine.Vector;

namespace XEngine.Runtime.Utils;

/// <summary>
/// A simple math parser that can evaluate basic arithmetic expressions.
/// Supports addition, subtraction, multiplication, division, and exponentiation.
/// Also supports parentheses and variables, and applies the C operator precedence.
///
/// Notes:
/// Ignores whitespace characters.
/// Variables are case-sensitive.
/// Variables must be defined in the Variables dictionary before parsing.
/// </summary>
public static class TinyMathParser
{
    public static readonly Dictionary<string, float> Variables = [];

    public static float Parse(string expression) => EvaluatePostfix(ShuntingYard(Tokenize(expression)));

    private static List<string> Tokenize(string expression)
    {
        List<string> rawTokens = [];
        int i = 0;
        while (i < expression.Length)
        {
            char c = expression[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c is '+' or '-' or '*' or '/' or '^' or '(' or ')')
            {
                rawTokens.Add(c.ToString());
                i++;
            }
            else if (c is >= '0' and <= '9')
            {
                int start = i;
                while (i < expression.Length && expression[i] is >= '0' and <= '9')
                    i++;
                if (i + 1 < expression.Length && expression[i] == '.' && expression[i + 1] is >= '0' and <= '9')
                {
                    i++;
                    while (i < expression.Length && expression[i] is >= '0' and <= '9')
                        i++;
                }
                rawTokens.Add(expression.Substring(start, i - start));
            }
            else if ((c is >= 'a' and <= 'z') || (c is >= 'A' and <= 'Z'))
            {
                int start = i;
                while (i < expression.Length && ((expression[i] is >= 'a' and <= 'z') || (expression[i] is >= 'A' and <= 'Z')))
                    i++;
                rawTokens.Add(expression.Substring(start, i - start));
            }
            else
            {
                i++;
            }
        }

        List<string> tokens = new(rawTokens.Count);
        for (int t = 0; t < rawTokens.Count; t++)
        {
            if (rawTokens[t] == "-" && (t == 0 || "^*/(-+".Contains(rawTokens[t - 1])))
            {
                if (t + 1 < rawTokens.Count && float.TryParse("-" + rawTokens[t + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out _))
                    tokens.Add("-" + rawTokens[t++ + 1]);
            }
            else
            {
                tokens.Add(rawTokens[t]);
            }
        }
        return tokens;
    }

    private static List<string> ShuntingYard(List<string> tokens)
    {
        List<string> output = [];
        Stack<string> operatorStack = new();
        foreach (string token in tokens)
        {
            if (float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out _) || Variables.ContainsKey(token))
                output.Add(token);
            else if (token == "(")
                operatorStack.Push(token);
            else if (token == ")")
            {
                while (operatorStack.Count > 0 && operatorStack.Peek() != "(")
                    output.Add(operatorStack.Pop());
                if (operatorStack.Count == 0)
                    throw new ArgumentException("Mismatched parentheses");
                operatorStack.Pop();
            }
            else
            {
                while (operatorStack.Count > 0 && GetPrecedence(token) <= GetPrecedence(operatorStack.Peek()))
                    output.Add(operatorStack.Pop());
                operatorStack.Push(token);
            }
        }
        while (operatorStack.Count > 0)
        {
            if (operatorStack.Peek() == "(")
                throw new ArgumentException("Mismatched parentheses");
            output.Add(operatorStack.Pop());
        }
        return output;
    }

    private static float EvaluatePostfix(List<string> postfix)
    {
        Stack<float> stack = new();
        foreach (string token in postfix)
        {
            if (float.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out float number))
                stack.Push(number);
            else if (Variables.TryGetValue(token, out float variableValue))
                stack.Push(variableValue);
            else
            {
                if (stack.Count < 2)
                    throw new ArgumentException("Invalid expression");
                float result = ApplyOperator(token, stack.Pop(), stack.Pop());
                stack.Push(result);
            }
        }
        if (stack.Count != 1)
            throw new ArgumentException("Invalid expression");
        return stack.Pop();
    }

    private static int GetPrecedence(string op) => op switch { "+" or "-" => 1, "*" or "/" => 2, "^" => 3, _ => 0 };

    private static float ApplyOperator(string op, float r, float l) => op switch
    {
        "+" => l + r,
        "-" => l - r,
        "*" => l * r,
        "/" => l / r,
        "^" => Maths.Pow(l, r),
        _ => throw new ArgumentException($"Invalid operator: {op}"),
    };
}
