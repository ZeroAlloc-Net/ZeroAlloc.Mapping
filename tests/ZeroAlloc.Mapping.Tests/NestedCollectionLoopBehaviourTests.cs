namespace ZeroAlloc.Mapping.Tests
{
    using NestedLoopBehaviour;

    /// <summary>
    /// Behaviour of the generated collection loops where their emitted names could clash: members
    /// named like the locals and parameters of a loop, and members that share an element mapping.
    /// </summary>
    public class NestedCollectionLoopBehaviourTests
    {
        [Fact]
        public void Map_MembersNamedLikeLoopLocals_MapEveryMember()
        {
            var src = new Collide(Items(1, 2), Items(3), Items(4, 5, 6), Items(7), Array(8, 9), Enumerable(10, 11));

            var dst = CollideMappings.Map(src);

            Assert.Equal(new[] { 1, 2 }, dst.x.Select(i => i.Id));
            Assert.Equal(new[] { 3 }, dst.src.Select(i => i.Id));
            Assert.Equal(new[] { 4, 5, 6 }, dst.tracker.Select(i => i.Id));
            Assert.Equal(new[] { 7 }, dst.__dst.Select(i => i.Id));
            Assert.Equal(new[] { 8, 9 }, dst.__i.Select(i => i.Id));
            Assert.Equal(new[] { 10, 11 }, dst.__list.Select(i => i.Id));
        }

        [Fact]
        public void Map_MembersNamedLikeLoopLocals_NullMemberStillThrows()
        {
            Assert.Throws<ArgumentNullException>(() =>
                CollideMappings.Map(new Collide(null!, Items(), Items(), Items(), Array(), Enumerable())));
        }

        [Fact]
        public void Map_CycleSafe_MembersNamedLikeTheTracker_MapEveryMember()
        {
            var shared = new LoopChild { Id = 5 };
            var src = new CycleSafeCollide
            {
                x = new List<LoopChild> { shared, new() { Id = 6 } },
                tracker = new List<LoopChild> { shared },
                __i = new[] { new LoopChild { Id = 7 } },
            };

            var dst = CycleSafeCollideMappings.Map(src);

            Assert.Equal(new[] { 5, 6 }, dst.x!.Select(i => i.Id));
            Assert.Equal(new[] { 7 }, dst.__i!.Select(i => i.Id));
            // One tracker serves the whole object graph, so a child met twice maps to one instance.
            Assert.Same(dst.x![0], dst.tracker![0]);
        }

        [Fact]
        public void Map_NullableElements_AreMappedAndKeepTheirNulls()
        {
            var dst = NullableMappings.Map(new NullableSrc([1, null, 3], new int?[] { null, 2 }));

            Assert.Equal(new long?[] { 1, null, 3 }, dst.Numbers);
            Assert.Equal(new long?[] { null, 2 }, dst.Array);
        }

        /// <summary>
        /// Pins what the collection overloads of a CycleSafe mapper do today: each element is mapped
        /// by the single-element Map, with its own tracker, so a child shared by two elements is
        /// cloned twice, while a child shared inside one element is cloned once.
        /// </summary>
        [Fact]
        public void Map_CycleSafe_CollectionOverload_GivesEveryElementItsOwnTracker()
        {
            var shared = new LoopChild { Id = 1 };
            var parents = new List<CsParentLoop>
            {
                new() { First = shared, Second = shared },
                new() { First = shared, Second = shared },
            };

            var dst = CsParentLoopMappings.Map(parents);

            Assert.Same(dst[0].First, dst[0].Second);
            Assert.Same(dst[1].First, dst[1].Second);
            Assert.NotSame(dst[0].First, dst[1].First);
        }

        private static List<LoopItem> Items(params int[] ids) => ids.Select(i => new LoopItem(i)).ToList();
        private static LoopItem[] Array(params int[] ids) => ids.Select(i => new LoopItem(i)).ToArray();
        private static IEnumerable<LoopItem> Enumerable(params int[] ids) => ids.Select(i => new LoopItem(i));
    }
}

namespace ZeroAlloc.Mapping.Tests.NestedLoopBehaviour
{
    public sealed record LoopItem(int Id);
    public sealed record LoopItemDto(int Id);

#pragma warning disable IDE1006, CA1707 // the members are named like the generated locals on purpose
    public sealed record Collide(
        List<LoopItem> x, List<LoopItem> src, List<LoopItem> tracker, List<LoopItem> __dst, LoopItem[] __i,
        IEnumerable<LoopItem> __list);

    public sealed record CollideDto(
        List<LoopItemDto> x, List<LoopItemDto> src, List<LoopItemDto> tracker, List<LoopItemDto> __dst, LoopItemDto[] __i,
        IEnumerable<LoopItemDto> __list);

    [Map<LoopItem, LoopItemDto>]
    [Map<Collide, CollideDto>]
    public static partial class CollideMappings { }

    public sealed class LoopChild { public int Id { get; set; } }
    public sealed class LoopChildDto { public int Id { get; set; } }

    public sealed class CycleSafeCollide
    {
        public List<LoopChild>? x { get; set; }
        public List<LoopChild>? tracker { get; set; }
        public LoopChild[]? __i { get; set; }
    }

    public sealed class CycleSafeCollideDto
    {
        public List<LoopChildDto>? x { get; set; }
        public List<LoopChildDto>? tracker { get; set; }
        public LoopChildDto[]? __i { get; set; }
    }
#pragma warning restore IDE1006, CA1707

    [Map<LoopChild, LoopChildDto>(CycleSafe = true)]
    [Map<CycleSafeCollide, CycleSafeCollideDto>(CycleSafe = true)]
    public static partial class CycleSafeCollideMappings { }

    public sealed record NullableSrc(List<int?> Numbers, int?[] Array);
    public sealed record NullableDst(List<long?> Numbers, long?[] Array);

    [Map<NullableSrc, NullableDst>]
    public static partial class NullableMappings { }

    public sealed class CsParentLoop { public LoopChild? First { get; set; } public LoopChild? Second { get; set; } }
    public sealed class CsParentLoopDto { public LoopChildDto? First { get; set; } public LoopChildDto? Second { get; set; } }

    [Map<LoopChild, LoopChildDto>(CycleSafe = true)]
    [Map<CsParentLoop, CsParentLoopDto>(CycleSafe = true)]
    public static partial class CsParentLoopMappings { }
}
