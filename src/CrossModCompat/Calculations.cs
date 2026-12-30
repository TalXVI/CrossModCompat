using System;
using System.Collections.Generic;
using System.Linq;

namespace CrossModCompat
{
    public sealed class ResourceStack<TItem, TSource>
        where TItem : notnull
        where TSource : notnull
    {
        public readonly TItem Id;
        public readonly TSource Source;
        public readonly string Name;
        public readonly int Quality;
        public readonly int WorldLevel;
        public readonly int Count;
        public readonly bool Container;
        public readonly int Index;
        public bool Spare { get; init; } = true;

        public ResourceStack(
            TItem id,
            TSource source,
            string name,
            int quality,
            int worldLevel,
            int count,
            bool container,
            int index = 0
        )
        {
            Id = id;
            Source = source;
            Name = name;
            Quality = quality;
            WorldLevel = worldLevel;
            Count = count;
            Container = container;
            Index = index;
        }
    }

    public sealed class ResourceNeed<TSource>
    {
        public readonly string Name;
        public readonly int MaximumQuality;
        public readonly int Count;
        public readonly Func<TSource, bool> AllowsSource;

        public ResourceNeed(string name, int maximumQuality, int count, Func<TSource, bool> allowsSource)
        {
            Name = name;
            MaximumQuality = maximumQuality;
            Count = count;
            AllowsSource = allowsSource;
        }
    }

    public sealed class Allocation<TItem, TSource>
        where TItem : notnull
        where TSource : notnull
    {
        public readonly ResourceStack<TItem, TSource> Stack;
        public readonly int Count;

        public Allocation(ResourceStack<TItem, TSource> stack, int count)
        {
            Stack = stack;
            Count = count;
        }
    }

    public sealed class SelectedIngredient<TItem, TSource>
        where TItem : notnull
        where TSource : notnull
    {
        public readonly ResourceNeed<TSource> Need;
        public readonly int Tier;
        public readonly IReadOnlyList<Allocation<TItem, TSource>> Allocations;

        public SelectedIngredient(ResourceNeed<TSource> need, int tier, List<Allocation<TItem, TSource>> allocations)
        {
            Need = need;
            Tier = tier;
            Allocations = allocations.AsReadOnly();
        }
    }

    public sealed class IngredientPlan<TItem, TSource>
        where TItem : notnull
        where TSource : notnull
    {
        public readonly IReadOnlyList<SelectedIngredient<TItem, TSource>> Ingredients;

        public IngredientPlan(List<SelectedIngredient<TItem, TSource>> ingredients)
        {
            Ingredients = ingredients.AsReadOnly();
        }

        public IEnumerable<Allocation<TItem, TSource>> Allocations => Ingredients.SelectMany(i => i.Allocations);
    }

    public static class IngredientSelector
    {
        // ImpactfulSkills tries to leave your gear alone even if it means spending a higher quality.
        public static IngredientPlan<TItem, TSource>? Select<TItem, TSource>(
            IReadOnlyList<ResourceStack<TItem, TSource>> stacks,
            IReadOnlyList<ResourceNeed<TSource>> needs,
            int worldLevel,
            bool leaveOne
        )
            where TItem : notnull
            where TSource : notnull
        {
            var remaining = stacks.ToDictionary(s => s.Id, s => s.Count);
            var result = new List<SelectedIngredient<TItem, TSource>>();
            foreach (ResourceNeed<TSource> need in needs)
            {
                if (need.Count <= 0)
                    continue;

                SelectedIngredient<TItem, TSource>? selected = SelectNeed(
                    stacks,
                    remaining,
                    need,
                    worldLevel,
                    leaveOne
                );

                if (selected == null)
                    return null;

                result.Add(selected);
            }

            return new IngredientPlan<TItem, TSource>(result);
        }

        private static SelectedIngredient<TItem, TSource>? SelectNeed<TItem, TSource>(
            IReadOnlyList<ResourceStack<TItem, TSource>> stacks,
            Dictionary<TItem, int> remaining,
            ResourceNeed<TSource> need,
            int worldLevel,
            bool leaveOne
        )
            where TItem : notnull
            where TSource : notnull
        {
            var candidates = stacks
                .Where(s => s.Name == need.Name && s.WorldLevel >= worldLevel && need.AllowsSource(s.Source))
                .ToList();

            int Capacity(IEnumerable<ResourceStack<TItem, TSource>> subset)
            {
                return subset
                    .GroupBy(s => s.Source)
                    .Sum(group =>
                        Usable(group.Sum(s => remaining[s.Id]), group.First(), candidates, remaining, leaveOne)
                    );
            }

            if (Capacity(candidates) < need.Count)
                return null;

            int tier = SelectTier(need, candidates, Capacity);
            if (tier > 0 && candidates.Exists(s => !s.Spare))
                candidates = candidates.OrderByDescending(s => s.Spare).ToList();

            List<Allocation<TItem, TSource>>? allocations =
                Allocate(need, candidates, remaining, tier, leaveOne)
                ?? throw new InvalidOperationException("Selection capacity and allocation disagreed.");

            return new SelectedIngredient<TItem, TSource>(need, tier, allocations);
        }

        private static int SelectTier<TItem, TSource>(
            ResourceNeed<TSource> need,
            List<ResourceStack<TItem, TSource>> candidates,
            Func<IEnumerable<ResourceStack<TItem, TSource>>, int> capacity
        )
            where TItem : notnull
            where TSource : notnull
        {
            if (need.MaximumQuality <= 1)
                return 0;

            int includingGear = 0;
            for (int quality = 1; quality <= need.MaximumQuality; quality++)
            {
                IEnumerable<ResourceStack<TItem, TSource>> tier = candidates.Where(s => s.Quality == quality);
                if (capacity(tier.Where(s => s.Spare)) >= need.Count)
                    return quality;

                if (includingGear == 0 && capacity(tier) >= need.Count)
                    includingGear = quality;
            }

            return includingGear;
        }

        private static List<Allocation<TItem, TSource>>? Allocate<TItem, TSource>(
            ResourceNeed<TSource> need,
            List<ResourceStack<TItem, TSource>> candidates,
            Dictionary<TItem, int> remaining,
            int tier,
            bool leaveOne
        )
            where TItem : notnull
            where TSource : notnull
        {
            int outstanding = need.Count;
            var allocations = new List<Allocation<TItem, TSource>>();
            foreach (ResourceStack<TItem, TSource> stack in candidates)
            {
                if (tier > 0 && stack.Quality != tier)
                    continue;

                int available = Usable(remaining[stack.Id], stack, candidates, remaining, leaveOne);
                int take = Math.Min(available, outstanding);
                if (take <= 0)
                    continue;

                allocations.Add(new Allocation<TItem, TSource>(stack, take));
                remaining[stack.Id] -= take;
                outstanding -= take;
                if (outstanding == 0)
                    break;
            }

            return outstanding == 0 ? allocations : null;
        }

        // Crafty's "leave one" keeps the last item of each kind in a chest
        public static int Available(int total, bool leaveOne) => leaveOne ? Math.Max(0, total - 1) : total;

        // Leave-one counts per chest, not per stack, so cap count by what the whole chest can spare
        private static int Usable<TItem, TSource>(
            int count,
            ResourceStack<TItem, TSource> stack,
            List<ResourceStack<TItem, TSource>> candidates,
            Dictionary<TItem, int> remaining,
            bool leaveOne
        )
            where TItem : notnull
            where TSource : notnull
        {
            if (!leaveOne || !stack.Container)
                return count;

            int total = candidates.Where(s => Equals(s.Source, stack.Source)).Sum(s => remaining[s.Id]);
            return Math.Min(count, Available(total, leaveOne));
        }
    }

    public enum ReservationState
    {
        Planned,
        Reserved,
        Committed,
        RolledBack,
    }

    public sealed class IngredientReservation<TItem, TSource>
        where TItem : notnull
        where TSource : notnull
    {
        private readonly IngredientPlan<TItem, TSource> plan;
        private readonly List<Saved> before = [];
        public ReservationState State { get; private set; }

        public IngredientReservation(IngredientPlan<TItem, TSource> plan)
        {
            this.plan = plan;
        }

        public bool Reserve(
            Func<ResourceStack<TItem, TSource>, int> currentCount,
            Func<Allocation<TItem, TSource>, bool> remove,
            Action<ResourceStack<TItem, TSource>, int> restore
        )
        {
            // Bail before saving anything if a stack came up short
            var counted = new List<Saved>();
            foreach (IGrouping<TItem, Allocation<TItem, TSource>> group in plan.Allocations.GroupBy(a => a.Stack.Id))
            {
                ResourceStack<TItem, TSource> stack = group.First().Stack;
                int count = currentCount(stack);
                if (count < group.Sum(a => a.Count))
                    return false;

                counted.Add(new Saved(stack, count));
            }

            before.AddRange(counted);

            try
            {
                foreach (Allocation<TItem, TSource> allocation in plan.Allocations)
                {
                    if (!remove(allocation))
                    {
                        Rollback(restore);
                        return false;
                    }
                }

                State = ReservationState.Reserved;
                return true;
            }
            catch
            {
                Rollback(restore);
                throw;
            }
        }

        public void Commit() => State = ReservationState.Committed;

        public void Rollback(Action<ResourceStack<TItem, TSource>, int> restore)
        {
            if (State is ReservationState.Committed or ReservationState.RolledBack)
                return;

            // Put stacks back in their original index order per source so we don't scramble the player's inventory
            IEnumerable<Saved> order = before
                .GroupBy(saved => saved.Stack.Source)
                .SelectMany(source => source.OrderBy(saved => saved.Stack.Index));

            foreach (Saved saved in order)
                restore(saved.Stack, saved.Count);

            State = ReservationState.RolledBack;
        }

        private readonly record struct Saved(ResourceStack<TItem, TSource> Stack, int Count);
    }
}
