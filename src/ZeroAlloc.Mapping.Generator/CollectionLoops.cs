using Microsoft.CodeAnalysis;
using System.Collections.Generic;
using System.Text;

namespace ZeroAlloc.Mapping.Generator;

/// <summary>
/// Maps a collection member element by element with a for loop, so the member allocates only
/// its destination collection and elements (#153).
/// </summary>
/// <remarks>
/// A member is mapped inside a single expression, a constructor argument or a property
/// assignment, so the loop lives in a private helper on the mapper class,
/// <c>__MapToList0</c>, <c>__MapToArray1</c> and so on, one per distinct member mapping. The
/// element mapping is written into the loop body, so the call to the element's <c>Map</c> is a
/// direct call the JIT can inline, as in the top-level collection overloads. A cycle-safe mapping
/// passes the tracker to the helper as an argument.
///
/// The helpers are emitted once per mapper class, and a mapping that is identical to an earlier
/// one shares its helper. A LINQ expression-tree projection does not use them: a query provider
/// cannot translate a call to a private method.
/// </remarks>
internal sealed class CollectionLoops
{
    private const string TrackerType = "global::System.Collections.Generic.Dictionary<object, object>";
    private const string ListType = "global::System.Collections.Generic.List";

    private static readonly SymbolDisplayFormat NullableQualifiedFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>The helper text by what it maps, in emit order.</summary>
    private readonly List<string> _helpers = new();
    private readonly Dictionary<string, string> _names = new(System.StringComparer.Ordinal);

    /// <summary>
    /// The expression that maps <paramref name="srcExpr"/> into a new <paramref name="dstKind"/>
    /// collection, mapping each element with <paramref name="elementExpr"/> written in terms of
    /// <paramref name="elementParam"/>. With <paramref name="withTracker"/>, the element
    /// expression may also use <c>tracker</c>. The source collection must not be null; a null
    /// throws <see cref="System.ArgumentNullException"/>, as <c>Enumerable.Select</c> did.
    /// </summary>
    public string Map(
        string srcExpr,
        ITypeSymbol srcCollection,
        ITypeSymbol srcElement,
        ITypeSymbol dstElement,
        string dstKind,
        string elementParam,
        string elementExpr,
        bool withTracker)
    {
        var toArray = dstKind == "array";
        var srcType = srcElement.ToDisplayString(NullableQualifiedFormat);
        var dstType = dstElement.ToDisplayString(NullableQualifiedFormat);
        var shape = Shape(srcCollection);

        // The helper's text, with a placeholder for its name, is what two mappings share.
        var template = BuildHelper(toArray, shape, srcType, dstType, withTracker, elementParam, elementExpr);
        if (!_names.TryGetValue(template, out var name))
        {
            name = (toArray ? "__MapToArray" : "__MapToList") + _helpers.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _names.Add(template, name);
            _helpers.Add(template.Replace(NamePlaceholder, name));
        }

        return withTracker ? name + "(" + srcExpr + ", tracker)" : name + "(" + srcExpr + ")";
    }

    /// <summary>Emits the helpers <see cref="Map"/> has called for, in the order they were first used.</summary>
    public void EmitHelpers(StringBuilder sb)
    {
        foreach (var helper in _helpers) sb.Append(helper);
    }

    private const string NamePlaceholder = "\u0001name\u0001";

    private enum SourceShape { List, Array, IList, IReadOnlyList, Enumerable }

    /// <summary>The overload a source collection of static type <paramref name="type"/> binds.</summary>
    private static SourceShape Shape(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol) return SourceShape.Array;
        if (type is not INamedTypeSymbol named) return SourceShape.Enumerable;
        return named.ConstructedFrom.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) switch
        {
            "global::System.Collections.Generic.List<T>" => SourceShape.List,
            "global::System.Collections.Generic.IList<T>" => SourceShape.IList,
            "global::System.Collections.Generic.IReadOnlyList<T>" => SourceShape.IReadOnlyList,
            _ => SourceShape.Enumerable,
        };
    }

    private static string ParameterType(SourceShape shape, string srcType) => shape switch
    {
        SourceShape.List => ListType + "<" + srcType + ">",
        SourceShape.Array => srcType + "[]",
        SourceShape.IList => "global::System.Collections.Generic.IList<" + srcType + ">",
        SourceShape.IReadOnlyList => "global::System.Collections.Generic.IReadOnlyList<" + srcType + ">",
        _ => "global::System.Collections.Generic.IEnumerable<" + srcType + ">",
    };

    private static string BuildHelper(
        bool toArray, SourceShape shape, string srcType, string dstElement, bool withTracker, string elementParam,
        string elementExpr)
    {
        var sb = new StringBuilder();
        var dstType = toArray ? dstElement + "[]" : ListType + "<" + dstElement + ">";

        sb.Append("    private static ").Append(dstType).Append(' ').Append(NamePlaceholder).Append('(')
          .Append(ParameterType(shape, srcType)).Append(" src");
        if (withTracker) sb.Append(", ").Append(TrackerType).Append(" tracker");
        sb.Append(")\n    {\n");
        sb.Append("        global::System.ArgumentNullException.ThrowIfNull(src);\n");

        if (shape == SourceShape.Enumerable)
        {
            // A list behind the interface is walked by index, without boxing an enumerator.
            sb.Append("        if (src is global::System.Collections.Generic.IList<").Append(srcType).Append("> __list)\n        {\n");
            EmitIndexLoop(sb, "            ", toArray, dstElement, srcType, "__list", "Count", elementParam, elementExpr, "__fromList");
            sb.Append("        }\n");
            EmitEnumerationLoop(sb, toArray, dstElement, srcType, elementParam, elementExpr);
        }
        else
        {
            EmitIndexLoop(sb, "        ", toArray, dstElement, srcType, "src", shape == SourceShape.Array ? "Length" : "Count",
                elementParam, elementExpr, "__dst");
        }

        sb.Append("    }\n");
        return sb.ToString();
    }

    private static void EmitIndexLoop(
        StringBuilder sb, string indent, bool toArray, string dstElement, string srcType, string src, string count,
        string elementParam, string elementExpr, string dst)
    {
        sb.Append(indent).Append("var ").Append(dst).Append(" = new ")
          .Append(toArray ? dstElement + "[" + src + "." + count + "]" : ListType + "<" + dstElement + ">(" + src + "." + count + ")")
          .Append(";\n");
        sb.Append(indent).Append("for (int __i = 0; __i < ").Append(src).Append('.').Append(count).Append("; __i++)\n");
        sb.Append(indent).Append("{\n");
        sb.Append(indent).Append("    ").Append(srcType).Append(' ').Append(elementParam).Append(" = ").Append(src).Append("[__i];\n");
        sb.Append(indent).Append("    ").Append(dst).Append(toArray ? "[__i] = " : ".Add(").Append(elementExpr)
          .Append(toArray ? ";\n" : ");\n");
        sb.Append(indent).Append("}\n");
        sb.Append(indent).Append("return ").Append(dst).Append(";\n");
    }

    /// <summary>
    /// A collection that can only be enumerated is sized up front when it knows its count. An
    /// array destination of one that does not is filled through a list, which is then copied.
    /// </summary>
    private static void EmitEnumerationLoop(
        StringBuilder sb, bool toArray, string dstElement, string srcType, string elementParam, string elementExpr)
    {
        if (toArray)
        {
            sb.Append("        if (global::System.Linq.Enumerable.TryGetNonEnumeratedCount(src, out var __count))\n        {\n");
            sb.Append("            var __array = new ").Append(dstElement).Append("[__count];\n");
            sb.Append("            var __i = 0;\n");
            sb.Append("            foreach (").Append(srcType).Append(' ').Append(elementParam).Append(" in src)\n");
            sb.Append("                __array[__i++] = ").Append(elementExpr).Append(";\n");
            sb.Append("            return __array;\n");
            sb.Append("        }\n");
            sb.Append("        var __dst = new ").Append(ListType).Append('<').Append(dstElement).Append(">();\n");
        }
        else
        {
            sb.Append("        var __dst = global::System.Linq.Enumerable.TryGetNonEnumeratedCount(src, out var __capacity)\n");
            sb.Append("            ? new ").Append(ListType).Append('<').Append(dstElement).Append(">(__capacity)\n");
            sb.Append("            : new ").Append(ListType).Append('<').Append(dstElement).Append(">();\n");
        }
        sb.Append("        foreach (").Append(srcType).Append(' ').Append(elementParam).Append(" in src)\n");
        sb.Append("            __dst.Add(").Append(elementExpr).Append(");\n");
        sb.Append("        return ").Append(toArray ? "__dst.ToArray()" : "__dst").Append(";\n");
    }
}
