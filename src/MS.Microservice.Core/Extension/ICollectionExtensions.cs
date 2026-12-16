using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.InteropServices;

namespace MS.Microservice.Core.Extension
{
    public static partial class ICollectionExtensions
    {
        extension<T>(ICollection<T>? source)
        {
            public bool IsNullOrEmpty()
            {
                return source == null || source.Count <= 0;
            }
        }

        extension<T>(ICollection<T> source)
        {
            public bool AddIfNotContains(T item)
            {
                Check.NotNull(source, nameof(source));

                if (source.Contains(item))
                {
                    return false;
                }

                source.Add(item);
                return true;
            }

            public IEnumerable<T> AddIfNotContains(IEnumerable<T> items)
            {
                Check.NotNull(source, nameof(source));

                var addedItems = new List<T>();

                foreach (var item in items)
                {
                    if (source.Contains(item))
                    {
                        continue;
                    }

                    source.Add(item);
                    addedItems.Add(item);
                }

                return addedItems;
            }

            public IList<T> RemoveAll(Func<T, bool> predicate)
            {
                ArgumentNullException.ThrowIfNull(source);
                ArgumentNullException.ThrowIfNull(predicate);
                if (source is IList<T> list)
                {
                    return RemoveMatches(list, predicate);
                }
                if (source is LinkedList<T> linked)
                {
                    var nodes = new List<LinkedListNode<T>>();
                    for (var node = linked.First; node is not null; node = node.Next)
                    {
                        if (predicate(node.Value))
                        {
                            nodes.Add(node);
                        }
                    }

                    foreach (var node in nodes)
                    {
                        linked.Remove(node);
                    }
                    return nodes.ConvertAll(node => node.Value);
                }

                var items = source.Where(predicate).ToList();
                foreach (var item in items)
                {
                    source.Remove(item);
                }
                return items;
            }

            public bool ContainsAll(IEnumerable<T> items, IEqualityComparer<T> comparer)
            {
                Check.NotNull(source, nameof(source));
                foreach (T item in items)
                {
                    if (!source.Contains(item, comparer))
                    {
                        return false;
                    }
                }
                return true;
            }
        }

        private static List<T> RemoveMatches<T>(IList<T> list, Func<T, bool> predicate)
        {
            // Evaluate once before any mutation. Equal items need not match the same predicate.
            var length = list.Count;
            var matches = ArrayPool<bool>.Shared.Rent(length);
            try
            {
                int count = 0;
                int index = 0;
                foreach (var item in list)
                {
                    var match = predicate(item);
                    matches[index++] = match;
                    if (match)
                    {
                        count++;
                    }
                }

                var removed = new List<T>(count);
                if (count == 0)
                {
                    return removed;
                }

                if (list is List<T> values)
                {
                    index = 0;
                    values.RemoveAll(item =>
                    {
                        if (!matches[index++])
                        {
                            return false;
                        }
                        removed.Add(item);
                        return true;
                    });
                }
                else
                {
                    for (int i = length - 1; i >= 0; i--)
                    {
                        if (matches[i])
                        {
                            removed.Add(list[i]);
                            list.RemoveAt(i);
                        }
                    }
                    removed.Reverse();
                }
                return removed;
            }
            finally
            {
                ArrayPool<bool>.Shared.Return(matches);
            }
        }

        extension<T>(IList<T> source)
        {
            public IList<T> Shuffle()
            {
                Check.NotNull(source, nameof(source));
                return ListHelper.Shuffle(source);
            }
        }

        extension<TSource1, TSource2, TKey>(IEnumerable<TSource1> first)
        {
            public IEnumerable<TSource1> IntersectBy(
                IEnumerable<TSource2> second,
                Func<TSource1, TKey> firstKeySelector,
                Func<TSource2, TKey> secondKeySelector)
            {
                HashSet<TKey> keys = new(second.Select(secondKeySelector));
                foreach (var element in first)
                {
                    if (keys.Contains(firstKeySelector(element)))
                    {
                        yield return element;
                    }
                }
            }
        }

        extension<TSource, TKey, TValue>(IEnumerable<TSource> source) where TKey : notnull
        {
            public Dictionary<TKey, TValue> ToDistinctDictionary(
                Func<TSource, TKey> keySelector,
                Func<TSource, TValue> valueSelector)
            {
                Dictionary<TKey, TValue> dictionary = new();
                foreach (var element in source)
                {
                    TKey key = keySelector(element);
                    if (!dictionary.ContainsKey(key))
                    {
                        dictionary.Add(key, valueSelector(element));
                    }
                }
                return dictionary;
            }
        }

        extension<T>(IEnumerable<T> target) where T : notnull
        {
            /// <summary>Ranks all matches by the first reference occurrence. Unmatched items retain their order.</summary>
            public IEnumerable<T> OrderByReference(IEnumerable<T> reference)
                => target.OrderByReference(reference, static item => item, static item => item);

            /// <summary>Matches one target per reference occurrence, then appends unused items in input order.</summary>
            public List<T> SafeOrderByReference(IEnumerable<T> reference)
                => MatchOccurrences(target, reference, static item => item, static item => item);
        }

        extension<TA, TB, TKey>(IEnumerable<TB> target) where TKey : notnull
        {
            /// <summary>Ranks all matches by the first reference occurrence. Unmatched items retain their order.</summary>
            public IEnumerable<TB> OrderByReference(
                IEnumerable<TA> reference,
                Func<TA, TKey> referenceSelector,
                Func<TB, TKey> targetSelector)
            {
                var ranks = new Dictionary<TKey, int>();
                foreach (var item in reference)
                {
                    if (referenceSelector(item) is { } key)
                    {
                        ranks.TryAdd(key, ranks.Count);
                    }
                }

                return target.OrderBy(item => targetSelector(item) is { } key && ranks.TryGetValue(key, out var rank)
                    ? rank : int.MaxValue);
            }

            /// <summary>Matches one target per reference occurrence, then appends unused items in input order.</summary>
            public IEnumerable<TB> SafeOrderByReference(
                IEnumerable<TA> reference,
                Func<TA, TKey> referenceSelector,
                Func<TB, TKey> targetSelector)
                => MatchOccurrences(target, reference, referenceSelector, targetSelector);
        }

        private static List<TB> MatchOccurrences<TA, TB, TKey>(
            IEnumerable<TB> target, IEnumerable<TA> reference,
            Func<TA, TKey> referenceSelector, Func<TB, TKey> targetSelector) where TKey : notnull
        {
            var items = target.ToList();
            var positions = new Dictionary<TKey, Queue<int>>();
            for (int i = 0; i < items.Count; i++)
            {
                if (targetSelector(items[i]) is not { } key)
                {
                    continue;
                }
                if (!positions.TryGetValue(key, out var queue))
                {
                    queue = new Queue<int>();
                    positions.Add(key, queue);
                }
                queue.Enqueue(i);
            }

            var used = new bool[items.Count];
            var result = new List<TB>(items.Count);
            foreach (var item in reference)
            {
                if (referenceSelector(item) is { } key && positions.TryGetValue(key, out var queue)
                    && queue.TryDequeue(out var index))
                {
                    result.Add(items[index]);
                    used[index] = true;
                }
            }
            for (int i = 0; i < items.Count; i++)
            {
                if (!used[i])
                {
                    result.Add(items[i]);
                }
            }
            return result;
        }
    }

    public static partial class ListHelper
    {
        public static List<T> Shuffle<T>(IList<T> source)
        {
            var random = Random.Shared;
            var result = new List<T>(source);
            for (int i = 0; i < result.Count; i++)
            {
                int j = random.Next(i, result.Count);
                if (j != i)
                {
                    (result[j], result[i]) = (result[i], result[j]);
                }
            }
            return result;
        }

        extension<T>(List<T> list) where T : IEquatable<T>
        {
            /// <summary>
            /// 原地洗牌；元素数量至少为二且值互不相等时保证全部错位，重复值尽力错位且始终有限结束。
            /// </summary>
            public void ValidatedShuffle()
            {
                if (list.Count <= 1)
                {
                    return;
                }

                var originalOrder = list.ToList();
                int maxAttempts = 10;
                int attempt = 0;

                do
                {
                    attempt++;
                    PerformAdvancedShuffle(list);
                }
                while (HasSignificantOrderPreservation(originalOrder, list) && attempt < maxAttempts);
                RepairFixedPositions(list, originalOrder);
            }
        }

        internal static void PerformAdvancedShuffle<T>(List<T> list)
        {
            var random = Random.Shared;
            for (int phase = 0; phase < 3; phase++)
            {
                // 阶段1：官方原地洗牌；Span 使用期间不增删元素。
                random.Shuffle(CollectionsMarshal.AsSpan(list));

                // 阶段2：随机交换
                int swaps = list.Count * 2;
                for (int i = 0; i < swaps; i++)
                {
                    int a = random.Next(list.Count);
                    int b = random.Next(list.Count);
                    (list[a], list[b]) = (list[b], list[a]);
                }
            }
        }

        /// <summary>
        /// 检查是否还有显著的顺序保持
        /// </summary>
        private static bool HasSignificantOrderPreservation<T>(List<T> original, List<T> shuffled) where T : IEquatable<T>
        {
            int preservedCount = 0;
            int consecutivePreserved = 0;
            int maxConsecutive = 0;

            for (int i = 0; i < Math.Min(original.Count, shuffled.Count); i++)
            {
                if (EqualityComparer<T>.Default.Equals(original[i], shuffled[i]))
                {
                    preservedCount++;
                    consecutivePreserved++;
                    maxConsecutive = Math.Max(maxConsecutive, consecutivePreserved);
                }
                else
                {
                    consecutivePreserved = 0;
                }
            }

            // 如果保持原位置的元素超过10%，或连续3个以上元素保持顺序，认为洗牌不充分
            double preservationRate = (double)preservedCount / original.Count;
            return preservationRate > 0.1 || maxConsecutive > 2;
        }

        /// <summary>
        /// 轮换固定位置；重复值不一定能完全错位，不通过随机重试寻找不存在的候选。
        /// </summary>
        internal static void RepairFixedPositions<T>(List<T> list, IReadOnlyList<T> originalOrder)
        {
            var comparer = EqualityComparer<T>.Default;
            int firstFixed = -1;
            int previousFixed = -1;
            for (int i = 0; i < list.Count; i++)
            {
                if (!comparer.Equals(list[i], originalOrder[i]))
                {
                    continue;
                }

                if (previousFixed >= 0)
                {
                    (list[previousFixed], list[i]) = (list[i], list[previousFixed]);
                }
                else
                {
                    firstFixed = i;
                }
                previousFixed = i;
            }

            if (firstFixed < 0 || firstFixed != previousFixed)
            {
                return;
            }

            for (int i = 0; i < list.Count; i++)
            {
                if (i != firstFixed &&
                    !comparer.Equals(list[i], originalOrder[firstFixed]) &&
                    !comparer.Equals(list[firstFixed], originalOrder[i]))
                {
                    (list[firstFixed], list[i]) = (list[i], list[firstFixed]);
                    return;
                }
            }
        }
    }
}
