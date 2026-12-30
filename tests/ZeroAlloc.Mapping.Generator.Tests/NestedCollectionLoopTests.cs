using ZeroAlloc.TestHelpers;

namespace ZeroAlloc.Mapping.Generator.Tests;

/// <summary>
/// A collection member with a nested element mapping maps through a for-loop helper, not
/// <c>Enumerable.ToList(Enumerable.Select(...))</c>, in every mode and for every collection shape
/// the generator supports (#153).
/// </summary>
public class NestedCollectionLoopTests
{
    private static readonly string[] Shapes =
    {
        "List<{0}>", "{0}[]", "IList<{0}>", "IReadOnlyList<{0}>",
        "ICollection<{0}>", "IReadOnlyCollection<{0}>", "IEnumerable<{0}>",
    };

    public static TheoryData<string, string, string> ShapesAndModes()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var mode in new[] { "Map", "CycleSafe", "DeepClone", "DeepCloneCycleSafe", "UpdateInPlace" })
        {
            // Each shape into itself, and the ones that change the kind of collection.
            foreach (var shape in Shapes) data.Add(mode, shape, shape);
            data.Add(mode, "List<{0}>", "{0}[]");
            data.Add(mode, "{0}[]", "List<{0}>");
            data.Add(mode, "IEnumerable<{0}>", "{0}[]");
            data.Add(mode, "IReadOnlyCollection<{0}>", "IReadOnlyList<{0}>");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(ShapesAndModes))]
    public void NestedCollectionMember_CompilesCleanly_WithoutLinq(string mode, string from, string to)
    {
        var source = Source(mode, from, to);
        var run = TestHarness.RunGeneratorAndCompile(source);

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.Errors);
        Assert.DoesNotContain(run.Warnings, d => d.Id.StartsWith("CS86", StringComparison.Ordinal));

        var output = TestHarness.RunGenerator(source);
        Assert.DoesNotContain("Enumerable.Select(src.Items", output, StringComparison.Ordinal);
        Assert.DoesNotContain("Enumerable.ToList(global::System.Linq.Enumerable.Select", output, StringComparison.Ordinal);
        Assert.Contains("__MapTo", output, StringComparison.Ordinal);
    }

    [Fact]
    public void EveryShape_EmitsOnlyTheHelpersItUses()
    {
        var source = """
            using ZeroAlloc.Mapping;
            using System.Collections.Generic;
            namespace App;
            public sealed record ItemSrc(int Id);
            public sealed record ItemDst(int Id);
            public sealed record Src(
                List<ItemSrc> AsList, ItemSrc[] AsArray, IList<ItemSrc> AsIList, IReadOnlyList<ItemSrc> AsReadOnlyList,
                ICollection<ItemSrc> AsCollection, IEnumerable<ItemSrc> AsEnumerable, List<ItemSrc> ListToArray,
                IEnumerable<ItemSrc> EnumerableToArray);
            public sealed record Dst(
                List<ItemDst> AsList, ItemDst[] AsArray, IList<ItemDst> AsIList, IReadOnlyList<ItemDst> AsReadOnlyList,
                ICollection<ItemDst> AsCollection, IEnumerable<ItemDst> AsEnumerable, ItemDst[] ListToArray,
                ItemDst[] EnumerableToArray);
            [Map<Src, Dst>]
            [Map<ItemSrc, ItemDst>]
            [SkipCollectionOverloads]
            public static partial class M { }
            """;
        GeneratorSnapshot.VerifyText(TestHarness.RunGenerator(source));
    }

    private const string SameElementTwiceSource = """
            namespace App;
            public sealed record ItemSrc(int Id);
            public sealed record ItemDst(int Id);
            public sealed record Src(List<ItemSrc> A, List<ItemSrc> B, ItemSrc[] C, List<ItemSrc> x, List<ItemSrc> src,
                List<ItemSrc> tracker, List<ItemSrc> __dst, ItemSrc[] __i, IEnumerable<ItemSrc> __list);
            public sealed record Dst(List<ItemDst> A, List<ItemDst> B, ItemDst[] C, List<ItemDst> x, List<ItemDst> src,
                List<ItemDst> tracker, List<ItemDst> __dst, ItemDst[] __i, IEnumerable<ItemDst> __list);
            [Map<Src, Dst>]
            [Map<ItemSrc, ItemDst>]
            public static partial class M { }
            """;

    private const string CycleSafeNamedLikeLocalsSource = """
            namespace App;
            public sealed class ItemSrc { public int Id { get; set; } }
            public sealed class ItemDst { public int Id { get; set; } }
            public sealed class Src { public List<ItemSrc>? x { get; set; } public List<ItemSrc>? tracker { get; set; } public ItemSrc[]? __i { get; set; } public List<ItemSrc>? src { get; set; } }
            public sealed class Dst { public List<ItemDst>? x { get; set; } public List<ItemDst>? tracker { get; set; } public ItemDst[]? __i { get; set; } public List<ItemDst>? src { get; set; } }
            [Map<Src, Dst>(CycleSafe = true)]
            [Map<ItemSrc, ItemDst>(CycleSafe = true)]
            public static partial class M { }
            """;

    private const string NullableElementsSource = """
            namespace App;
            public sealed record Src(List<int?> Numbers, List<string?> Names, int?[] Array);
            public sealed record Dst(List<long?> Numbers, List<string?> Names, long?[] Array);
            [Map<Src, Dst>]
            public static partial class M { }
            """;

    private const string GenericNestedHostSource = """
            namespace Other { public sealed record ItemSrc(int Id); public sealed record ItemDst(int Id); }
            namespace App
            {
                public sealed record Src(List<Other.ItemSrc> Items, Other.ItemSrc[] Array);
                public sealed record Dst(List<Other.ItemDst> Items, Other.ItemDst[] Array);
                public static class Types
                {
                    public sealed record Inner(int Id);
                    public sealed record InnerDto(int Id);
                    public sealed record Wrap(List<Inner> Inners);
                    public sealed record WrapDto(List<InnerDto> Inners);
                }
                public partial class Holder<T>
                {
                    public static partial class Mappers<U>
                    {
                        [Map<Src, Dst>] [Map<Other.ItemSrc, Other.ItemDst>] [Map<Types.Wrap, Types.WrapDto>] [Map<Types.Inner, Types.InnerDto>]
                        public static partial class Inside { }
                    }
                }
            }
            """;

    private const string NestedLoopsSource = """
            namespace App;
            public sealed class ItemSrc { public int Id { get; set; } }
            public sealed class GroupSrc { public ItemSrc[]? Items { get; set; } }
            public sealed class RootSrc { public List<GroupSrc>? Groups { get; set; } }
            [Map<RootSrc, RootSrc>(DeepClone = true, CycleSafe = true)]
            public static partial class M { }
            """;

    public static TheoryData<string, string> EdgeCases() => new()
    {
        { "SameElementTwice", SameElementTwiceSource },
        { "CycleSafeNamedLikeLocals", CycleSafeNamedLikeLocalsSource },
        { "NullableElements", NullableElementsSource },
        { "GenericNestedHost", GenericNestedHostSource },
        { "NestedLoops", NestedLoopsSource },
    };

    [Theory]
    [MemberData(nameof(EdgeCases))]
    public void EdgeCase_CompilesCleanly(string name, string body)
    {
        var source = "#nullable enable\nusing ZeroAlloc.Mapping;\nusing System.Collections.Generic;\n" + body;
        var run = TestHarness.RunGeneratorAndCompile(source);

        Assert.True(run.GeneratorDiagnostics.Count == 0, name + ": " + Describe(run.GeneratorDiagnostics));
        Assert.True(run.Errors.Count == 0, name + ": " + Describe(run.Errors));
        Assert.True(run.Warnings.Count == 0, name + ": " + Describe(run.Warnings));
    }

    [Fact]
    public void TwoMembersWithTheSameMapping_ShareOneHelper()
    {
        var output = TestHarness.RunGenerator("""
            using ZeroAlloc.Mapping;
            using System.Collections.Generic;
            namespace App;
            public sealed record ItemSrc(int Id);
            public sealed record ItemDst(int Id);
            public sealed record Src(List<ItemSrc> A, List<ItemSrc> B);
            public sealed record Dst(List<ItemDst> A, List<ItemDst> B);
            [Map<Src, Dst>]
            [Map<ItemSrc, ItemDst>]
            [SkipCollectionOverloads]
            public static partial class M { }
            """);

        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(
            output, @"private static [^\n]* __MapToList\d+\(", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(5)));
    }

    private static string Describe(IEnumerable<Microsoft.CodeAnalysis.Diagnostic> diagnostics) =>
        string.Join("; ", diagnostics.Select(d => d.ToString()));

    private static string Source(string mode, string from, string to)
    {
        var src = string.Format(System.Globalization.CultureInfo.InvariantCulture, from, "ItemSrc");
        var dst = string.Format(System.Globalization.CultureInfo.InvariantCulture, to, mode.StartsWith("DeepClone", StringComparison.Ordinal) ? "ItemSrc" : "ItemDst");
        var (attributes, partial) = mode switch
        {
            "Map" => ("[Map<Src, Dst>]\n[Map<ItemSrc, ItemDst>]", ""),
            "CycleSafe" => ("[Map<Src, Dst>(CycleSafe = true)]\n[Map<ItemSrc, ItemDst>(CycleSafe = true)]", ""),
            "DeepClone" => ("[Map<Src, Dst>(DeepClone = true)]", ""),
            "DeepCloneCycleSafe" => ("[Map<Src, Dst>(DeepClone = true, CycleSafe = true)]", ""),
            _ => ("[Map<Src, Dst>]\n[Map<ItemSrc, ItemDst>]", "public static partial void Map(Src src, Dst existingDst);"),
        };
        // [Map] builds the destination through its constructor; the other modes set properties.
        var types = mode == "Map"
            ? $"public sealed record Src({src} Items);\npublic sealed record Dst({dst} Items);"
            : $"public sealed class Src {{ public {src} Items {{ get; set; }} = null!; }}\n" +
              $"public sealed class Dst {{ public {dst} Items {{ get; set; }} = null!; }}";
        return $$"""
            #nullable enable
            using ZeroAlloc.Mapping;
            using System.Collections.Generic;
            namespace App;
            public sealed class ItemSrc { public int Id { get; set; } }
            public sealed class ItemDst { public int Id { get; set; } }
            {{types}}
            {{attributes}}
            public static partial class M { {{partial}} }
            """;
    }
}
