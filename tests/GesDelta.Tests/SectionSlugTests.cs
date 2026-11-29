using GesDelta.Core;

namespace GesDelta.Tests;

[TestFixture]
public class SectionSlugTests
{
    [TestCase("Neural Networks", "neural-networks")]
    [TestCase("NEURAL NETWORKS", "neural-networks")]
    [TestCase("Нейронные сети", "нейронные-сети")]
    [TestCase("Нейросимвольные системы (NeSy)",
        "нейросимвольные-системы-nesy")]
    [TestCase("Версия 2.0", "версия-20")]
    [TestCase("  Нейросети  ", "нейросети")]
    [TestCase("Нейронные   сети", "нейронные-сети")]
    [TestCase("Нейронные\tсети", "нейронные-сети")]
    [TestCase("Нейронные---сети", "нейронные-сети")]
    [TestCase("---Нейросети---", "нейросети")]
    [TestCase("Нейросети!", "нейросети")]
    [TestCase("AI/ML", "aiml")]
    [TestCase("Ёлка", "ёлка")]
    [TestCase("AI 🤖", "ai")]
    public void Create_ValidTitle_ReturnsExpectedSlug(
        string title,
        string expected)
    {
        Assert.That(
            SectionSlug.Create(title),
            Is.EqualTo(expected));
    }

    [TestCase("")]
    [TestCase("   ")]
    [TestCase("!?.,")]
    [TestCase("---")]
    [TestCase("🤖")]
    public void Create_EmptySlug_ThrowsArgumentException(
        string title)
    {
        Assert.Throws<ArgumentException>(
            () => SectionSlug.Create(title));
    }

    [Test]
    public void Create_NullTitle_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(
            () => SectionSlug.Create(null!));
    }

    [TestCase("Нейросети", "НЕЙРОСЕТИ!")]
    [TestCase("Neural Networks", "neural---networks")]
    [TestCase("Гибридные системы", " Гибридные  системы ")]
    public void Create_EquivalentTitles_ProduceSameSlug(
        string first,
        string second)
    {
        Assert.That(
            SectionSlug.Create(first),
            Is.EqualTo(SectionSlug.Create(second)));
    }

    [TestCase("Нейронные сети")]
    [TestCase("AI/ML")]
    [TestCase("---Neuro-Symbolic Systems!--")]
    public void Create_ExistingSlug_RemainsUnchanged(
        string title)
    {
        var slug = SectionSlug.Create(title);

        Assert.That(
            SectionSlug.Create(slug),
            Is.EqualTo(slug));
    }
}