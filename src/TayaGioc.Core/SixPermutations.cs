namespace TayaGioc.Core;

internal static class SixPermutations
{
    // Keep all exact ties observable. Never use iteration order as a tie breaker.
    internal static IEnumerable<int[]> All()
    {
        int[] order = [0, 1, 2, 3, 4, 5];
        while (true)
        {
            yield return [.. order];
            int i = order.Length - 2;
            while (i >= 0 && order[i] >= order[i + 1]) i--;
            if (i < 0) yield break;
            int j = order.Length - 1;
            while (order[j] <= order[i]) j--;
            (order[i], order[j]) = (order[j], order[i]);
            Array.Reverse(order, i + 1, order.Length - i - 1);
        }
    }
}
