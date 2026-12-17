using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace EndPointBlank.Truncation;

/// <summary>
/// The XML counterpart of <see cref="FastJsonTruncator"/>: prunes an XML document to a byte budget while
/// keeping it parseable (depth 6, 20 children, 20 attributes, 200 bytes of text, 100 bytes per attribute).
/// </summary>
public static class XmlTruncator
{
    /// <summary>The default byte budget.</summary>
    public const int MaxBytes = 10_000;

    internal const int MaxDepth = 6;
    internal const int MaxChildren = 20;
    internal const int MaxAttributes = 20;
    internal const int MaxText = 200;
    internal const int MaxAttributeText = 100;
    private const string TextSuffix = "...";
    private const string Marker = "<truncated/>";

    /// <summary>Truncates <paramref name="xml"/> to <paramref name="limit"/> bytes.</summary>
    /// <param name="xml">The document.</param>
    /// <param name="limit">The byte budget.</param>
    /// <returns>The bounded document, or <c>""</c> for empty input.</returns>
    public static string Truncate(string? xml, int limit = MaxBytes)
    {
        if (string.IsNullOrEmpty(xml))
        {
            return string.Empty;
        }

        if (Encoding.UTF8.GetByteCount(xml) <= limit)
        {
            return xml;
        }

        XElement root;
        try
        {
            root = XElement.Parse(xml, LoadOptions.None);
        }
        catch (XmlException)
        {
            return StringTruncator.Truncate(xml, limit, Marker);
        }

        var output = Prune(root, 0).ToString(SaveOptions.DisableFormatting);
        if (Encoding.UTF8.GetByteCount(output) <= limit)
        {
            return output;
        }

        var name = root.Name.LocalName;
        var compact = $"<{name}>{Marker}</{name}>";
        return Encoding.UTF8.GetByteCount(compact) <= limit ? compact : Marker;
    }

    private static XElement Prune(XElement element, int depth)
    {
        var pruned = new XElement(element.Name.LocalName);
        foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration).Take(MaxAttributes))
        {
            pruned.SetAttributeValue(attribute.Name.LocalName, TruncateText(attribute.Value, MaxAttributeText));
        }

        if (depth >= MaxDepth)
        {
            pruned.Add(new XElement("truncated"));
            return pruned;
        }

        // The element's own leading text, as ElementTree's .text: the text before its first child.
        var leading = string.Concat(element.Nodes().TakeWhile(n => n is XText).Cast<XText>().Select(t => t.Value));
        if (leading.Length > 0)
        {
            pruned.Add(new XText(TruncateText(leading, MaxText)));
        }

        var count = 0;
        foreach (var child in element.Elements())
        {
            if (count >= MaxChildren)
            {
                pruned.Add(new XElement("truncated"));
                break;
            }

            pruned.Add(Prune(child, depth + 1));
            count++;
        }

        return pruned;
    }

    private static string TruncateText(string text, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(text) <= maxBytes)
        {
            return text;
        }

        return StringTruncator.Utf8Prefix(text, maxBytes - TextSuffix.Length) + TextSuffix;
    }
}
