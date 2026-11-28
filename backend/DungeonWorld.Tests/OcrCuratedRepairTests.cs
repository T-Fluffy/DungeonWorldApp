using DungeonWorld.Core.Text;
using FluentAssertions;

namespace DungeonWorld.Tests;

/// <summary>
/// Wave 3 of the OCR readability repair: the curated table for damage the automatic
/// waves deliberately refuse. Rows are exact-case, word-bounded, and were each
/// admitted only after their catalogue contexts were reviewed (the table file
/// documents the evidence classes). Exits are digits and appear in no row, so they
/// cannot move.
/// </summary>
public class OcrCuratedRepairTests
{
    [Theory]
    [InlineData("Will you try opening Lhe door", "Will you try opening The door")]
    [InlineData("In the nick of Hme, your Spell", "In the nick of Time, your Spell")]
    [InlineData("I'he door in the centre?", "The door in the centre?")]
    [InlineData("rejoicing, T'm free! I'm free!", "rejoicing, I'm free! I'm free!")]
    [InlineData("the palace of Tord Tsietsin", "the palace of Lord Tsietsin")]
    [InlineData("Tose 1 He STAMINA pint", "Lose 1 He STAMINA pint")]
    [InlineData("Ttis obviously some sort", "It's obviously some sort")]
    [InlineData("knock you to the Hoor", "knock you to the Floor")]
    [InlineData("Aftera short time it turns", "After a short time it turns")]
    [InlineData("ignore thal Allack Bowed", "ignore thal Attack Bowed")]
    [InlineData("deduct 1 point FROm VOUT SKILL", "deduct 1 point FROm YOUR SKILL")]
    public void Repair_AppliesReviewedMisreads(string input, string expected)
    {
        OcrCuratedRepair.Repair(input).Should().Be(expected);
    }

    [Fact]
    public void Repair_FixesStatBlockGarbles()
    {
        const string text = "HYDRA SEILL 10 STAMINA 17 and PYGMY SKILL 6 STAMINAG";
        OcrCuratedRepair.Repair(text).Should()
            .Be("HYDRA SKILL 10 STAMINA 17 and PYGMY SKILL 6 STAMINA");
    }

    [Fact]
    public void Repair_FixesSpaceAndHyphenSplitStatLabelsAsPhrases()
    {
        // Bare "STAMIN" is deliberately NOT a row: only the phrase repairs are safe.
        const string text = "equal to your STAMIN A score and lose 2 sTAMI- NA points";
        OcrCuratedRepair.Repair(text).Should()
            .Be("equal to your STAMINA score and lose 2 stamina points");
    }

    [Fact]
    public void Repair_FixesNameVariantsToTheCanonicalPrint()
    {
        const string text = "no trace of Yartromo. Svmm looks around, and Raraak dispels";
        OcrCuratedRepair.Repair(text).Should()
            .Be("no trace of Yaztromo. Symm looks around, and Razaak dispels");
    }

    [Fact]
    public void Repair_IsCaseSensitiveAndLeavesCorrectTextAlone()
    {
        const string text = "The door and the floor and with your corridor";
        OcrCuratedRepair.Repair(text).Should().Be(text);
    }

    [Fact]
    public void Repair_NeverTouchesExits()
    {
        const string text = "turn to 33- 40, or turn to 45 at once";
        OcrCuratedRepair.Repair(text).Should().Be(text);
    }

    [Fact]
    public void Repair_IsIdempotent()
    {
        const string text = "Wilh pride he opens Lhe door and you Tose 2 STAMINAG.";
        var once = OcrCuratedRepair.Repair(text);
        OcrCuratedRepair.Repair(once).Should().Be(once);
    }
}
