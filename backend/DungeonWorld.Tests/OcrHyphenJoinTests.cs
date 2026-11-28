using DungeonWorld.Core.Text;
using FluentAssertions;

namespace DungeonWorld.Tests;

/// <summary>
/// Wave 1 of the OCR readability repair. The join rule is deliberately conservative:
/// it merges a hyphen-space pair only when the left side is a fragment (not a word of
/// its own) and the concatenation is a dictionary word. Everything else — printed
/// compounds, unbroken compounds, exits — must stay byte-for-byte identical.
/// </summary>
public class OcrHyphenJoinTests
{
    [Theory]
    [InlineData("the hut for some- thing useful", "the hut for something useful")]
    [InlineData("but can- not hear anything", "but cannot hear anything")]
    [InlineData("reveals no- thing of interest", "reveals nothing of interest")]
    [InlineData("some- what relieved", "somewhat relieved")]
    [InlineData("How- ever, it has", "However, it has")]
    [InlineData("crawl out backwards from under- neath", "crawl out backwards from underneath")]
    public void Repair_JoinsNeverHyphenatedWordsEvenWhenHalvesAreWords(string input, string expected)
    {
        OcrHyphenJoin.Repair(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("ponder your situa- tion", "ponder your situation")]
    [InlineData("More Skele- tons! Four of them", "More Skeletons! Four of them")]
    [InlineData("a magnifi- cent bow", "a magnificent bow")]
    [InlineData("the sorcer- er pulls a scimitar", "the sorcerer pulls a scimitar")]
    [InlineData("moving indepen- dently of the wind", "moving independently of the wind")]
    [InlineData("You may con- tinue either way", "You may continue either way")]
    [InlineData("your En- gineering Officer on board", "your Engineering Officer on board")]
    [InlineData("the effigy im- mediately jerks its limbs", "the effigy immediately jerks its limbs")]
    public void Repair_JoinsPrinterHyphenationWhenTheJoinIsAWord(string input, string expected)
    {
        OcrHyphenJoin.Repair(input).Should().Be(expected);
    }

    [Theory]
    [InlineData("a half- way house")]              // both halves are words: a printed compound break
    [InlineData("your pass- age onward")]           // right "age" is a word: leave the break
    [InlineData("them- selves are watching")]       // right "selves" is a word: leave the break
    [InlineData("the row- ing boat capsizes")]       // right "ing" is a dictionary word: leave the break
    [InlineData("the brast- ulation stumbles")]    // the join is not a word: leave
    [InlineData("an Ape-Dog howls")]                // no space after the hyphen: never matched
    [InlineData("turn to 33- 40 at once")]          // digits cannot match: exits are safe
    [InlineData("half-way through")]
    public void Repair_LeavesCompoundsAndNonWordsAlone(string input)
    {
        OcrHyphenJoin.Repair(input).Should().Be(input);
    }

    [Fact]
    public void Repair_IsIdempotent()
    {
        const string text = "You pause to ponder your situa- tion near the junc- tion.";
        var once = OcrHyphenJoin.Repair(text);
        OcrHyphenJoin.Repair(once).Should().Be(once);
    }

    [Fact]
    public void Repair_JoinsAcrossTheFullCorpusPatternButNotSentenceStartsOfCompoundWords()
    {
        // The audit's canonical damage sample from FF01: capitalised left, mid-prose.
        const string text = "Record the Gold on your Adven- ture Sheet.";
        OcrHyphenJoin.Repair(text).Should().Be("Record the Gold on your Adventure Sheet.");
    }
}
