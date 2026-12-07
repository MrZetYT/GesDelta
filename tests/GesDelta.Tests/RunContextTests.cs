using System.Text.Json;
using GesDelta.Core.Enums;
using GesDelta.Core.Models;

namespace GesDelta.Tests;

public class RunContextTests
{
    [Test]
    public void Queue_PreservesOrderAndDoesNotRepeatIds()
    {
        var context = new RunContext(1, 2, RunTrigger.Manual, 10);
        context.EnqueueChange(11);
        context.EnqueueChange(12);
        context.EnqueueChange(11);
        Assert.That(context.TryDequeueChange(out var first), Is.True);
        context.EnqueueChange(11);
        Assert.That(context.TryDequeueChange(out var second), Is.True);
        Assert.That(context.TryDequeueChange(out _), Is.False);
        Assert.That(new[] { first, second }, Is.EqualTo(new long[] { 11, 12 }));
    }

    [Test]
    public void Accept_UpdatesDescriptionButPreservesOriginalVersion()
    {
        var context = new RunContext(1, 2, RunTrigger.Manual, 10);
        var original = DescriptionDocument.Empty("Topic");
        context.InitializeDescription(original, 3);
        var updated = new DescriptionDocument("Topic", [new DescriptionSection("Section", "Fact [c:42]")]);
        var result = new DescriptionWriteResult(11, updated, [], [], ChangeStatus.Done,
            "summary", DescriptionChanged: true, ConfirmOnly: false);

        context.Accept(result);
        Assert.Multiple(() =>
        {
            Assert.That(context.Description, Is.SameAs(updated));
            Assert.That(context.ExpectedVersionNo, Is.EqualTo(3));
            Assert.That(context.AcceptedResults, Is.EqualTo(new[] { result }));
            Assert.That(original.IsEmpty, Is.True);
            Assert.Throws<InvalidOperationException>(() => context.Accept(result));
        });
    }

    [Test]
    public void Stats_SerializeWithDocumentedJsonKeys()
    {
        var context = new RunContext(1, 2, RunTrigger.Scheduled, 2);
        context.Stats.RecordSource(new SourceCollectReport("rss", true, null, 4, 1, 0, 0, 0));
        context.Stats.RecordSource(new SourceCollectReport("bad", false, "timeout", 0, 0, 0, 0, 0));
        context.Stats.RecordDetection(DetectionVerdict.New);
        context.Stats.RecordDetection(DetectionVerdict.ParseError);
        context.Stats.RecordDetection(DetectionVerdict.OverBudget);
        context.Stats.Pending = 1;
        context.NewBudget.Consume();
        context.AddTokens(15);
        context.AddTokens(27);
        using var json = JsonDocument.Parse(context.Stats.ToJson());
        var root = json.RootElement;
        Assert.Multiple(() =>
        {
            Assert.That(root.GetProperty("checked").GetInt32(), Is.EqualTo(4));
            Assert.That(root.GetProperty("new").GetInt32(), Is.EqualTo(1));
            Assert.That(root.GetProperty("failed").GetInt32(), Is.EqualTo(3));
            Assert.That(root.GetProperty("overBudget").GetInt32(), Is.EqualTo(1));
            Assert.That(root.GetProperty("pending").GetInt32(), Is.EqualTo(1));
            Assert.That(context.NewBudget.Remaining, Is.EqualTo(1));
            Assert.That(context.TokensUsed, Is.EqualTo(42));
        });
    }
}
