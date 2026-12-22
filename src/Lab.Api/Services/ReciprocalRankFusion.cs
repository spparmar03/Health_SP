namespace Lab.Api.Services;

/// <summary>Reciprocal Rank Fusion (RRF): merges ranked lists by position, so their scores need not be comparable.</summary>
public static class ReciprocalRankFusion
{
    private const int RankConstant = 60;

    /// <summary>
    /// Score of a code = sum of 1 / (60 + rank) over the lists it appears in (rank starts at 1), highest first.
    /// Ties keep the order in which codes are first seen, reading the lists in the order given.
    /// </summary>
    public static IReadOnlyList<(string Code, double Score)> Merge(params IReadOnlyList<string>[] lists) =>
        lists
            .SelectMany(list => list.Select((code, index) => (Code: code, Score: 1.0 / (RankConstant + index + 1))))
            .GroupBy(entry => entry.Code)          // groups come out in first-seen order
            .Select(group => (Code: group.Key, Score: group.Sum(entry => entry.Score)))
            .OrderByDescending(entry => entry.Score) // a stable sort, so ties stay in that order
            .ToList();
}
