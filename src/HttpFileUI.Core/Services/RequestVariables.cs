using System.Text.Json;
using System.Xml;
using HttpFileUI.Core.Models;

namespace HttpFileUI.Core.Services;

/// <summary>
/// <c>{{login.response.body.$.token}}</c> and friends: values taken from the last response (or request) of a named
/// request. Bodies take <c>*</c>, a JSONPath (<c>$.a.b[0]</c>, <c>$['a b']</c>) or an XPath (<c>/root/token</c>);
/// headers take a header name.
/// </summary>
public static class RequestVariables
{
    /// <summary>True if <paramref name="expression"/> looks like <c>name.response...</c> or <c>name.request...</c>.</summary>
    public static bool TryParse(string expression, out string name, out bool response, out string part, out string selector)
    {
        name = part = selector = string.Empty;
        response = false;
        var pieces = expression.Split('.', 4);
        if (pieces.Length < 4 || pieces[0].Length == 0)
        {
            return false;
        }

        var kind = pieces[1].ToLowerInvariant();
        part = pieces[2].ToLowerInvariant();
        if (kind is not ("response" or "request") || part is not ("body" or "headers"))
        {
            return false;
        }

        name = pieces[0];
        response = kind == "response";
        selector = pieces[3];
        return true;
    }

    /// <summary>The value, or throws <see cref="InvalidOperationException"/> with a readable reason.</summary>
    public static string Evaluate(Exchange exchange, bool response, string part, string selector)
    {
        ArgumentNullException.ThrowIfNull(exchange);
        ArgumentNullException.ThrowIfNull(selector);
        if (response && exchange.Response is null)
        {
            throw new InvalidOperationException("its last run got no response");
        }

        if (part == "headers")
        {
            var value = response ? exchange.Response!.HeaderValue(selector) : exchange.Request.HeaderValue(selector);
            return value ?? throw new InvalidOperationException($"no {selector} header");
        }

        var body = response ? BodyDecoder.Decode(exchange.Response!).Text : exchange.Request.BodyText ?? string.Empty;
        if (selector == "*")
        {
            return body;
        }

        if (selector.StartsWith('$'))
        {
            return JsonPath(body, selector);
        }

        if (selector.StartsWith('/'))
        {
            return XPath(body, selector);
        }

        throw new InvalidOperationException($"\"{selector}\" should be *, a JSONPath ($.name) or an XPath (/name)");
    }

    internal static string JsonPath(string json, string path)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("the body isn't JSON");
        }

        using (doc)
        {
            var current = doc.RootElement;
            foreach (var step in JsonPathSteps(path))
            {
                if (step is int index)
                {
                    if (current.ValueKind != JsonValueKind.Array || index >= current.GetArrayLength())
                    {
                        throw new InvalidOperationException($"{path}: no item [{index}]");
                    }

                    current = current[index];
                }
                else
                {
                    var name = (string)step;
                    if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(name, out var next))
                    {
                        throw new InvalidOperationException($"{path}: no \"{name}\"");
                    }

                    current = next;
                }
            }

            return current.ValueKind switch
            {
                JsonValueKind.String => current.GetString() ?? string.Empty,
                JsonValueKind.Null => string.Empty,
                _ => current.GetRawText(),
            };
        }
    }

    /// <summary>Steps of a simple JSONPath: names (string) and array indexes (int).</summary>
    internal static List<object> JsonPathSteps(string path)
    {
        var steps = new List<object>();
        var i = 1; // skip $
        while (i < path.Length)
        {
            switch (path[i])
            {
                case '.':
                {
                    var start = ++i;
                    while (i < path.Length && path[i] != '.' && path[i] != '[')
                    {
                        i++;
                    }

                    if (i > start)
                    {
                        steps.Add(path[start..i]);
                    }

                    break;
                }
                case '[':
                {
                    var close = path.IndexOf(']', i);
                    if (close < 0)
                    {
                        throw new InvalidOperationException($"{path}: missing ]");
                    }

                    var inner = path[(i + 1)..close].Trim();
                    if (inner.Length >= 2 && (inner[0] == '\'' || inner[0] == '"') && inner[^1] == inner[0])
                    {
                        steps.Add(inner[1..^1]);
                    }
                    else if (int.TryParse(inner, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index))
                    {
                        steps.Add(index);
                    }
                    else
                    {
                        throw new InvalidOperationException($"{path}: [{inner}] isn't supported (use a name or an index)");
                    }

                    i = close + 1;
                    break;
                }
                default:
                    throw new InvalidOperationException($"{path}: unexpected '{path[i]}'");
            }
        }

        return steps;
    }

    internal static string XPath(string xml, string path)
    {
        var doc = new XmlDocument { XmlResolver = null };
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            doc.Load(reader);
        }
        catch (XmlException)
        {
            throw new InvalidOperationException("the body isn't XML");
        }

        try
        {
            var node = doc.SelectSingleNode(path) ?? throw new InvalidOperationException($"{path}: no match");
            return node.InnerText;
        }
        catch (System.Xml.XPath.XPathException ex)
        {
            throw new InvalidOperationException($"{path}: {ex.Message}");
        }
    }
}
