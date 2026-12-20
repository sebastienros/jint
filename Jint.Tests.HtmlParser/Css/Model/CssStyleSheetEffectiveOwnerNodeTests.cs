using System.Runtime.CompilerServices;
using Jint.HtmlParser;
using Jint.HtmlParser.Css.Model;
using Jint.HtmlParser.Css.Values;

namespace Jint.Tests.HtmlParser.Css.Model;

// The cascade scopes every rule it tries by the tree of its sheet's owner node, and a rule of an imported sheet,
// which has no owner node of its own, by that of the sheet at the root of its import chain (CSS Shadow §4,
// https://drafts.csswg.org/css-shadow-1/#shadow-cascading). The shared user-agent sheet has neither an owner node
// nor an import owner, and is asked about for every rule of it the cascade tries.
[TestFixture]
public sealed class CssStyleSheetEffectiveOwnerNodeTests
{
    private const int Calls = 1000;
    private const int AllocationWindows = 5;

    private static CssValueWork Work() => new(default);
    private static CssImportRule Import(CssStyleSheet sheet, int index = 0) => (CssImportRule) sheet.Rules[index];

    // Rows: the shape asked about, its length, and the distinct sheets the walk visits before it stops. An owned or
    // ownerless chain of n sheets is asked about at its far end; a cycle of n sheets at one of its sheets, and a tail
    // into one at the sheet importing into it. The walk keeps its first sixteen sheets inline and only a longer walk
    // guards with a set, so the rows straddle sixteen.
    private static readonly (string Shape, int Length, int Sheets)[] Rows =
    [
        ("owned chain", 1, 1),
        ("owned chain", 2, 2),
        ("owned chain", 3, 3),
        ("owned chain", 16, 16),
        ("owned chain", 17, 17),
        ("owned chain", 40, 40),
        ("ownerless chain", 1, 1),
        ("ownerless chain", 2, 2),
        ("ownerless chain", 16, 16),
        ("ownerless chain", 17, 17),
        ("removed import", 1, 1),
        ("cycle", 1, 1),
        ("cycle", 2, 2),
        ("cycle", 15, 15),
        ("cycle", 16, 16),
        ("cycle", 17, 17),
        ("cycle", 40, 40),
        ("tail into cycle", 1, 2),
        ("tail into cycle", 2, 3),
        ("tail into cycle", 15, 16),
        ("tail into cycle", 16, 17),
    ];

    private static IEnumerable<object[]> Shapes() => Rows.Select(row => new object[] { row.Shape, row.Length });
    private static IEnumerable<object[]> ShapesAndSheets() => Rows.Select(row => new object[] { row.Shape, row.Length, row.Sheets });

    [TestCaseSource(nameof(Shapes))]
    public void ResolvesTheOwnerNodeOfTheSheetAtTheRootOfItsImportChain(string shape, int length)
    {
        var sheet = Build(shape, length, out var owner);
        var resolved = sheet.EffectiveOwnerNode(Work());
        if (owner is null) resolved.Should().BeNull();
        else resolved.Should().BeSameAs(owner);
    }

    // The walk charges one unit per distinct sheet and checks cancellation on entry and on exit, whatever it finds:
    // with 4096 - n units already charged, the walk's n-th unit reaches the polling boundary and adds a third check.
    [TestCaseSource(nameof(ShapesAndSheets))]
    public void ChargesOneUnitPerDistinctSheetBetweenTwoCancellationChecks(string shape, int length, int sheets)
    {
        var sheet = Build(shape, length, out _);
        Checkpoints(sheet, 4095 - sheets).Should().Be(2);
        Checkpoints(sheet, 4096 - sheets).Should().Be(3);
        Assert.Throws<OperationCanceledException>(() => sheet.EffectiveOwnerNode(new CssValueWork(new CancellationToken(true))));
    }

    // The walk charges each sheet before it reads the sheet's attachment, so whatever the checkpoint that charge
    // reaches does to the sheet is what the walk reads. Rows: an ownerless chain of n sheets asked about at its far
    // end, whose root (the one sheet of a chain that may be given an owner node) is the n-th sheet charged: the
    // first sheet itself; a later one, kept in the walk's 16-slot buffer; one past the switch to the set. With
    // 4096 - n units already charged, the root's charge reaches the 4096-unit polling boundary, and the second
    // checkpoint, after the one on entry, gives the root an owner node.
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(16)]
    [TestCase(17)]
    [TestCase(40)]
    public void ChargesASheetBeforeReadingItsAttachment(int sheets)
    {
        var first = Chain(sheets, null, out var root);
        var owner = Document.CreateHtml().CreateElement("style");
        var checkpoints = 0;
        var work = new CssValueWork(default, () =>
        {
            if (++checkpoints == 2) root.SetAttachment(new CssStyleSheetAttachment { OwnerNode = owner });
        });
        work.Charge(4096 - sheets);
        checkpoints.Should().Be(0);
        first.EffectiveOwnerNode(work).Should().BeSameAs(owner);
        checkpoints.Should().Be(3);
    }

    [Test]
    public void ANestedImportInheritsTheShadowTreeOfTheRootSheetsOwner()
    {
        var document = Document.CreateHtml();
        var owner = document.CreateElement("style");
        var host = document.CreateElement("div");
        var shadow = ShadowTree.Attach(host, new ShadowRootInit(ShadowRootMode.Open), default);
        shadow.AppendChild(owner);
        var root = CssStyleSheet.Parse("@import 'one'; root {}");
        root.SetAttachment(new CssStyleSheetAttachment { OwnerNode = owner });
        var one = CssStyleSheet.Parse("@import 'deep'; one {}");
        var deep = CssStyleSheet.Parse("deep {}");
        Import(root).SetStyleSheet(one, null, null, Work());
        Import(one).SetStyleSheet(deep, null, null, Work());
        deep.EffectiveOwnerNode(Work())!.TreeShadowRoot.Should().BeSameAs(shadow);
        one.EffectiveOwnerNode(Work())!.TreeShadowRoot.Should().BeSameAs(shadow);
    }

    // The cascade asks about the sheet of every rule it tries: the shared user-agent sheet, an owned sheet from
    // every caller but that one, an imported sheet for each of its rules. None of them may allocate.
    // The assertion is exact, on the cleanest of a few windows, as in GeneratedNameLookupTests: the window holds
    // nothing but calls, made from a method compiled straight to optimized code and warmed before any window
    // opens, and a call that allocates allocates in every window.
    [TestCase("owned chain", 1)]
    [TestCase("owned chain", 2)]
    [TestCase("owned chain", 3)]
    [TestCase("owned chain", 16)]
    [TestCase("ownerless chain", 1)]
    [TestCase("ownerless chain", 2)]
    [TestCase("removed import", 1)]
    [TestCase("cycle", 2)]
    [TestCase("cycle", 16)]
    [TestCase("tail into cycle", 2)]
    public void AnImportChainOfUpToSixteenSheetsResolvesWithoutAllocating(string shape, int length)
    {
        var sheet = Build(shape, length, out var owner);
        var work = Work();
        var expected = owner is null ? 0 : Calls;
        Resolve(sheet, work).Should().Be(expected);

        var fewest = long.MaxValue;
        for (var window = 0; window < AllocationWindows && fewest != 0; window++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var found = Resolve(sheet, work);
            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
            found.Should().Be(expected);
        }
        fewest.Should().Be(0, "a call that allocates allocates in each of the {0} windows", AllocationWindows);
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static int Resolve(CssStyleSheet sheet, CssValueWork work)
    {
        var found = 0;
        for (var i = 0; i < Calls; i++)
            if (sheet.EffectiveOwnerNode(work) is not null) found++;
        return found;
    }

    private static int Checkpoints(CssStyleSheet sheet, int precharged)
    {
        var checkpoints = 0;
        var work = new CssValueWork(default, () => checkpoints++);
        work.Charge(precharged);
        checkpoints.Should().Be(0);
        sheet.EffectiveOwnerNode(work);
        return checkpoints;
    }

    private static CssStyleSheet Build(string shape, int length, out Node? owner)
    {
        owner = null;
        switch (shape)
        {
            case "owned chain":
            {
                var element = Document.CreateHtml().CreateElement("style");
                owner = element;
                return Chain(length, element, out _);
            }
            case "ownerless chain":
                return Chain(length, null, out _);
            case "removed import":
            {
                // The child keeps its historical import owner, which no longer has a parent sheet.
                var parent = CssStyleSheet.Parse("@import 'child';");
                var child = CssStyleSheet.Parse("a {}");
                Import(parent).SetStyleSheet(child, null, null, Work());
                parent.DeleteRule(0);
                child.Attachment.ImportOwner.Should().NotBeNull();
                return child;
            }
            case "cycle":
                return Cycle(length, out _);
            case "tail into cycle":
                Cycle(length, out var tail);
                return tail;
            default:
                throw new ArgumentOutOfRangeException(nameof(shape), shape, null);
        }
    }

    // A chain of `sheets` sheets, each imported by the next, the last owned by `owner`; returns the first.
    private static CssStyleSheet Chain(int sheets, Node? owner, out CssStyleSheet root)
    {
        var first = CssStyleSheet.Parse("a {}");
        var current = first;
        for (var i = 1; i < sheets; i++)
        {
            var importer = CssStyleSheet.Parse("@import 'next';");
            Import(importer).SetStyleSheet(current, null, null, Work());
            current = importer;
        }
        if (owner is not null) current.SetAttachment(new CssStyleSheetAttachment { OwnerNode = owner });
        root = current;
        return first;
    }

    // Publication rejects an import that would close a cycle. Replace moves a sheet's rules, a published import
    // among them, into another sheet, and that can close one; the walk must still end. Builds a chain of `sheets`
    // sheets, then moves into its first sheet the import of its last, closing the cycle, and a second import whose
    // child is `tail`. Returns the first sheet of the cycle.
    private static CssStyleSheet Cycle(int sheets, out CssStyleSheet tail)
    {
        var first = Chain(sheets, null, out var last);
        var replacement = CssStyleSheet.Parse("@import 'last'; @import 'tail';");
        Import(replacement).SetStyleSheet(last, null, null, Work());
        tail = CssStyleSheet.Parse("t {}");
        Import(replacement, 1).SetStyleSheet(tail, null, null, Work());
        first.Replace(replacement, Work());
        last.Attachment.ImportOwner!.ParentStyleSheet.Should().BeSameAs(first);
        tail.Attachment.ImportOwner!.ParentStyleSheet.Should().BeSameAs(first);
        return first;
    }
}
