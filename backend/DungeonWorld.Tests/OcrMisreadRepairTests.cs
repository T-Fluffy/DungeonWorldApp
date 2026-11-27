using DungeonWorld.Core.Text;
using FluentAssertions;

namespace DungeonWorld.Tests;

/// <summary>
/// Wave 2 of the OCR readability repair: single-character misreads of common words
/// (vourself, retum, belore, oul). The rule fires only on a lowercase unknown token
/// with exactly one strong frequency-backed candidate, never after a hyphen (fragment
/// tails), never on attested below-floor real words, and never on capitals or digits —
/// so misread stat garbles like STAMINAS and every exit number are untouchable.
/// The frequency evidence comes from the embedded Raw-text corpus map, which makes
/// these expectations deterministic.
/// </summary>
public class OcrMisreadRepairTests
{
    [Theory]
    [InlineData("through the door and oul into the night", "through the door and out into the night")]
    [InlineData("You prepare vourself, and as the ball comes", "You prepare yourself, and as the ball comes")]
    [InlineData("something in retum. If you have any Gold", "something in return. If you have any Gold")]
    [InlineData("flailing aboul with your sword", "flailing about with your sword")]
    [InlineData("the bwo men you saw earlier", "the two men you saw earlier")]
    [InlineData("the room is emply. Will you", "the room is empty. Will you")]
    public void Repair_FixesFrequencyBackedMisreads(string input, string expected)
    {
        OcrMisreadRepair.Repair(input).Should().Be(expected);
    }

    [Fact]
    public void Repair_LeavesFragmentTailsAfterAHyphenAlone()
    {
        // "oppo- nent" survived wave 1 (a non-ASCII hyphen): "nent" is a fragment tail,
        // not a word to repair.
        const string text = "Your oppo- nent will make the first selection.";
        OcrMisreadRepair.Repair(text).Should().Be(text);
    }

    [Fact]
    public void Repair_LeavesAttestedBelowFloorRealWordsAlone()
    {
        const string text = "rather than the cruel gibes and the indignity";
        OcrMisreadRepair.Repair(text).Should().Be(text);
    }

    [Fact]
    public void Repair_LeavesCapitalDamageForCuration()
    {
        // Capitalised misreads (Lhe for The) and stat-block garbles (STAMINAS) are
        // curated per book; the rule only ever sees lowercase letter-runs.
        const string text = "Try opening Lhe door. SABRE-TOOTHED TIGER SKILL 11 STAMINAS 17";
        OcrMisreadRepair.Repair(text).Should().Be(text);
    }

    [Fact]
    public void Repair_LeavesWeaklySupportedCandidatesAlone()
    {
        // "moun" is a fragment of a split "mountain"; "moon" is neither common enough
        // in this corpus nor 20x the token to justify rewriting it.
        const string text = "you see the moun tain ahead";
        OcrMisreadRepair.Repair(text).Should().Be(text);
    }

    [Fact]
    public void Repair_NeverTouchesExitsOrChoiceNumbers()
    {
        const string text = "turn to 33- 40 at once, or turn to 45";
        OcrMisreadRepair.Repair(text).Should().Be(text);
    }

    [Fact]
    public void Repair_IsIdempotent()
    {
        const string text = "You prepare vourself and flail aboul before you retum.";
        var once = OcrMisreadRepair.Repair(text);
        OcrMisreadRepair.Repair(once).Should().Be(once);
    }
}
