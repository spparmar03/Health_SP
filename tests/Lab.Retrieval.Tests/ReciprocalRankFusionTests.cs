using Lab.Api.Services;

namespace Lab.Retrieval.Tests;

/// <summary>Unit tests for the hybrid merge. They need no API or database.</summary>
public class ReciprocalRankFusionTests
{
    [Fact]
    public void Code_in_both_lists_beats_a_code_that_is_first_in_only_one()
    {
        var merged = ReciprocalRankFusion.Merge(["A", "B"], ["C", "B"]);

        Assert.Equal("B", merged[0].Code);
        Assert.Equal(1.0 / 62 + 1.0 / 62, merged[0].Score, precision: 10);
        Assert.Equal(1.0 / 61, merged[1].Score, precision: 10);
    }

    [Fact]
    public void Ties_keep_the_order_in_which_codes_are_first_seen()
    {
        // A and C are both first in one list; B and D are both second in one list.
        Assert.Equal(["A", "C", "B", "D"], Codes(ReciprocalRankFusion.Merge(["A", "B"], ["C", "D"])));
        Assert.Equal(["C", "A", "D", "B"], Codes(ReciprocalRankFusion.Merge(["C", "D"], ["A", "B"])));
    }

    [Fact]
    public void Empty_lists_return_empty()
    {
        Assert.Empty(ReciprocalRankFusion.Merge([], []));
        Assert.Empty(ReciprocalRankFusion.Merge());
    }

    [Fact]
    public void One_empty_list_keeps_the_order_of_the_other() =>
        Assert.Equal(["A", "B", "C"], Codes(ReciprocalRankFusion.Merge([], ["A", "B", "C"])));

    private static string[] Codes(IReadOnlyList<(string Code, double Score)> merged) =>
        merged.Select(m => m.Code).ToArray();
}
