using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MFAAvalonia.ViewModels.Other;

/// <summary>一个用户自己建的标签分组：名字，加上属于它的实例 ID。</summary>
public sealed class TabGroupDefinition
{
    public string Name { get; set; } = string.Empty;

    public List<string> InstanceIds { get; set; } = new();
}

/// <summary>
/// 实例标签的分组、过滤和顺序映射。纯逻辑，不依赖界面，方便单元测试。
/// 分组由用户新建，实例由用户放进分组；名字前缀（第一个 '-' 之前的部分）只在第一次运行、
/// 还没有任何分组配置时用来替现有的实例自动分一遍组。
/// </summary>
public static class InstanceTabGrouping
{
    /// <summary>「全部」：不按分组过滤。</summary>
    public const string AllKey = "*";

    /// <summary>没有放进任何分组的实例所在的「组」。</summary>
    public const string UngroupedKey = "\u0001";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>实例名里第一个 '-' 之前的部分（去掉首尾空白）；没有或者为空时是 <see cref="UngroupedKey"/>。</summary>
    public static string GetGroupKey(string? instanceName)
    {
        var name = instanceName?.Trim();
        if (string.IsNullOrEmpty(name))
            return UngroupedKey;

        var index = name.IndexOf('-');
        if (index <= 0)
            return UngroupedKey;

        var prefix = name[..index].Trim();
        // 名字恰好以 "*-" 开头时不能和「全部」撞在一起
        return IsReserved(prefix) ? UngroupedKey : prefix;
    }

    private static bool IsReserved(string? name)
    {
        return string.IsNullOrEmpty(name) || name == AllKey || name == UngroupedKey;
    }

    /// <summary>
    /// 按实例名的前缀自动分组：每个前缀一个组，按首次出现的顺序；名字里没有 '-' 的实例不放进任何组。
    /// </summary>
    public static List<TabGroupDefinition> SeedFromNames(IEnumerable<(string Id, string? Name)> instances)
    {
        var groups = new List<TabGroupDefinition>();
        foreach (var (id, name) in instances)
        {
            var prefix = GetGroupKey(name);
            if (prefix == UngroupedKey)
                continue;

            var group = groups.FirstOrDefault(g => g.Name == prefix);
            if (group is null)
                groups.Add(group = new TabGroupDefinition { Name = prefix });

            if (!group.InstanceIds.Contains(id))
                group.InstanceIds.Add(id);
        }

        return groups;
    }

    /// <summary>实例所在的分组名；不在任何分组里时是 <see cref="UngroupedKey"/>。</summary>
    public static string GroupOf(string? instanceId, IReadOnlyList<TabGroupDefinition> groups)
    {
        if (!string.IsNullOrEmpty(instanceId))
        {
            foreach (var group in groups)
            {
                if (group.InstanceIds.Contains(instanceId))
                    return group.Name;
            }
        }

        return UngroupedKey;
    }

    /// <summary>新建一个空分组，排在最后。名字为空、是保留字或者已经有同名的分组时不建。</summary>
    public static bool AddGroup(IList<TabGroupDefinition> groups, string? name)
    {
        var trimmed = name?.Trim();
        if (IsReserved(trimmed) || groups.Any(g => g.Name == trimmed))
            return false;

        groups.Add(new TabGroupDefinition { Name = trimmed! });
        return true;
    }

    /// <summary>给分组改名，位置和成员都不变。新名字为空、是保留字或者和别的分组重名时不改。</summary>
    public static bool RenameGroup(IList<TabGroupDefinition> groups, string oldName, string? newName)
    {
        var trimmed = newName?.Trim();
        if (IsReserved(trimmed))
            return false;

        var group = groups.FirstOrDefault(g => g.Name == oldName);
        if (group is null || groups.Any(g => g != group && g.Name == trimmed))
            return false;

        group.Name = trimmed!;
        return true;
    }

    /// <summary>删除分组，里面的实例回到「未分组」。</summary>
    public static bool RemoveGroup(IList<TabGroupDefinition> groups, string name)
    {
        var group = groups.FirstOrDefault(g => g.Name == name);
        return group is not null && groups.Remove(group);
    }

    /// <summary>
    /// 把实例放进某个分组（同时从别的分组里拿出来）。
    /// <paramref name="targetGroup"/> 是 <see cref="UngroupedKey"/>、<see cref="AllKey"/> 或 null 时只是把它拿出所有分组。
    /// 目标分组不存在时什么都不改。
    /// </summary>
    public static bool Assign(IList<TabGroupDefinition> groups, string instanceId, string? targetGroup)
    {
        TabGroupDefinition? target = null;
        if (!IsReserved(targetGroup))
        {
            target = groups.FirstOrDefault(g => g.Name == targetGroup);
            if (target is null)
                return false;
        }

        var changed = false;
        foreach (var group in groups)
        {
            if (group != target)
                changed |= group.InstanceIds.Remove(instanceId);
        }

        if (target is null)
            return changed;

        if (target.InstanceIds.Contains(instanceId))
            return changed;

        target.InstanceIds.Add(instanceId);
        return true;
    }

    /// <summary>忘掉已经不存在的实例（配置被删除的实例），免得分组里越积越多。</summary>
    public static void ForgetInstances(IList<TabGroupDefinition> groups, IEnumerable<string> knownInstanceIds)
    {
        var known = knownInstanceIds.ToHashSet(StringComparer.Ordinal);
        foreach (var group in groups)
            group.InstanceIds.RemoveAll(id => !known.Contains(id));
    }

    /// <summary>从配置文件里读出分组；读不出来（没配置过、内容坏了）就当没有分组。</summary>
    public static List<TabGroupDefinition> ParseGroups(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new List<TabGroupDefinition>();

        try
        {
            var groups = JsonSerializer.Deserialize<List<TabGroupDefinition>>(json, JsonOptions);
            var result = new List<TabGroupDefinition>();
            if (groups is null)
                return result;

            foreach (var group in groups)
            {
                if (group is null || IsReserved(group.Name) || result.Any(g => g.Name == group.Name))
                    continue;

                group.InstanceIds ??= new List<string>();
                group.InstanceIds = group.InstanceIds.Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
                result.Add(group);
            }

            return result;
        }
        catch (JsonException)
        {
            return new List<TabGroupDefinition>();
        }
    }

    /// <summary>把分组写成 JSON 存进配置文件。</summary>
    public static string SerializeGroups(IReadOnlyList<TabGroupDefinition> groups)
    {
        return JsonSerializer.Serialize(groups, JsonOptions);
    }

    /// <summary>当前选中的是「全部」，或者正好是这个分组时，该分组的标签可见。</summary>
    public static bool IsVisible(string? activeGroupKey, string groupKey)
    {
        return activeGroupKey == AllKey
               || (!string.IsNullOrEmpty(activeGroupKey) && activeGroupKey == groupKey);
    }

    /// <summary>
    /// 切到分组 <paramref name="groupKey"/> 时该选中哪个标签：当前标签在这个分组里看得见就保持不变；
    /// 否则用这个分组上次停留的标签——它得还开着，而且还在这个分组里（被移到别的分组去之后就不算数了）；
    /// 再不然就是这个分组里排在最前的标签。分组里一个打开的实例都没有时返回 null。
    /// </summary>
    public static T? PickTabForGroup<T>(
        string groupKey,
        IReadOnlyList<TabGroupDefinition> groups,
        T? current,
        T? remembered,
        IReadOnlyList<T> tabs,
        Func<T, string> instanceIdOf)
        where T : class
    {
        if (current is not null && IsVisible(groupKey, GroupOf(instanceIdOf(current), groups)))
            return current;

        if (remembered is not null
            && tabs.Contains(remembered)
            && IsVisible(groupKey, GroupOf(instanceIdOf(remembered), groups)))
            return remembered;

        return tabs.FirstOrDefault(t => IsVisible(groupKey, GroupOf(instanceIdOf(t), groups)));
    }

    /// <summary>
    /// 从配置里读出「每个分组上次停在哪个实例」（分组名或 <see cref="UngroupedKey"/> → 实例 ID）。
    /// 读不出来（没配置过、内容坏了）就当没有；键是空的或是「全部」、值是空的条目丢掉。
    /// </summary>
    public static Dictionary<string, string> ParseLastActive(string? json)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
            return result;

        try
        {
            var saved = JsonSerializer.Deserialize<Dictionary<string, string>>(json, JsonOptions);
            if (saved is null)
                return result;

            foreach (var (group, instanceId) in saved)
            {
                if (string.IsNullOrEmpty(group) || group == AllKey || string.IsNullOrEmpty(instanceId))
                    continue;

                result[group] = instanceId;
            }
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        return result;
    }

    /// <summary>把「每个分组上次停在哪个实例」写成 JSON 存进配置文件；键按先后排好，内容没变时写出来的也就没变。</summary>
    public static string SerializeLastActive(IEnumerable<KeyValuePair<string, string>> lastActive)
    {
        ArgumentNullException.ThrowIfNull(lastActive);
        var ordered = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var (group, instanceId) in lastActive)
            ordered[group] = instanceId;
        return JsonSerializer.Serialize(ordered, JsonOptions);
    }

    /// <summary>
    /// 去掉已经没用的「上次停留」记录：分组没了（被删掉）、实例没了、或者实例已经被移到别的分组。
    /// 返回删掉的条数。
    /// </summary>
    public static int PruneLastActive(
        IDictionary<string, string> lastActive,
        IReadOnlyList<TabGroupDefinition> groups,
        IEnumerable<string> knownInstanceIds)
    {
        ArgumentNullException.ThrowIfNull(lastActive);
        ArgumentNullException.ThrowIfNull(groups);
        ArgumentNullException.ThrowIfNull(knownInstanceIds);

        var known = knownInstanceIds.ToHashSet(StringComparer.Ordinal);
        var groupNames = groups.Select(g => g.Name).ToHashSet(StringComparer.Ordinal);
        var stale = lastActive
            .Where(pair => (pair.Key != UngroupedKey && !groupNames.Contains(pair.Key))
                           || !known.Contains(pair.Value)
                           || GroupOf(pair.Value, groups) != pair.Key)
            .Select(pair => pair.Key)
            .ToList();

        foreach (var group in stale)
            lastActive.Remove(group);

        return stale.Count;
    }

    /// <summary>上次记住的分组还在就沿用它，否则回到「全部」。</summary>
    public static string NormalizeActiveKey(string? saved, IEnumerable<string> existingKeys)
    {
        return !string.IsNullOrEmpty(saved) && saved != AllKey && existingKeys.Contains(saved)
            ? saved
            : AllKey;
    }

    /// <summary>
    /// 把 <paramref name="visibleOrder"/> 里的先后顺序写回 <paramref name="master"/>：
    /// 这些项在 master 里原来占的位置不变，只是按新的先后重新填入；其它项一律不动。
    /// <paramref name="master"/> 是 <see cref="ObservableCollection{T}"/> 时是一步一步挪过去的：
    /// 每挪一步，整个列表都还是原来那些项（只是顺序不同），监听它的人不会看到「有一项重复了、另一项不见了」的中间状态。
    /// </summary>
    public static void ApplyVisibleOrder<T>(IList<T> master, IReadOnlyList<T> visibleOrder)
    {
        ArgumentNullException.ThrowIfNull(master);
        ArgumentNullException.ThrowIfNull(visibleOrder);
        if (visibleOrder.Count == 0)
            return;

        var visible = new HashSet<T>(visibleOrder);
        var slots = new List<int>();
        for (var i = 0; i < master.Count; i++)
        {
            if (visible.Contains(master[i]))
                slots.Add(i);
        }

        if (slots.Count != visibleOrder.Count)
        {
            throw new ArgumentException("visibleOrder 里有 master 中不存在的项，或者有重复项。", nameof(visibleOrder));
        }

        if (master is ObservableCollection<T> observable)
        {
            var target = new List<T>(master);
            for (var k = 0; k < slots.Count; k++)
                target[slots[k]] = visibleOrder[k];

            // 前面的位置排好之后就不再动；该到位的项在它后面，挪过来时只会把中间的项往后推一格
            for (var i = 0; i < target.Count; i++)
            {
                if (EqualityComparer<T>.Default.Equals(observable[i], target[i]))
                    continue;

                observable.Move(IndexOf(observable, target[i]), i);
            }

            return;
        }

        for (var k = 0; k < slots.Count; k++)
        {
            if (!EqualityComparer<T>.Default.Equals(master[slots[k]], visibleOrder[k]))
                master[slots[k]] = visibleOrder[k];
        }
    }

    private static int IndexOf<T>(IList<T> list, T item)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (EqualityComparer<T>.Default.Equals(list[i], item))
                return i;
        }

        return -1;
    }

    /// <summary>
    /// 让 <paramref name="visible"/> 逐项变成 <paramref name="desired"/>：不在其中的删掉，缺的插进来，位置不对的挪过去。
    /// 不整体重建，还在显示的项得以保留。<paramref name="visible"/> 里有重复项或多余的项、
    /// <paramref name="desired"/> 里有重复项，都不会出错（各只留第一个）。
    /// </summary>
    public static void SyncVisible<T>(IList<T> visible, IReadOnlyList<T> desired)
    {
        ArgumentNullException.ThrowIfNull(visible);
        ArgumentNullException.ThrowIfNull(desired);

        var wanted = new HashSet<T>();
        var target = new List<T>();
        foreach (var item in desired)
        {
            if (wanted.Add(item))
                target.Add(item);
        }

        // Keep the first occurrence of each requested tab without rescanning the prefix.
        var retained = new HashSet<T>();
        for (var i = 0; i < visible.Count; i++)
        {
            var item = visible[i];
            if (!wanted.Contains(item) || !retained.Add(item))
                visible.RemoveAt(i--);
        }

        // 从前往后补、挪。到第 i 项时，前面的位置已经是目标的前 i 项，所以挪动的下标一定有效
        var observable = visible as ObservableCollection<T>;
        for (var i = 0; i < target.Count; i++)
        {
            if (i < visible.Count && EqualityComparer<T>.Default.Equals(visible[i], target[i])) continue;
            var at = retained.Contains(target[i]) ? IndexOf(visible, target[i]) : -1;
            if (at < 0)
                visible.Insert(i, target[i]);
            else if (at > i && observable is not null)
                observable.Move(at, i);
            else if (at > i)
            {
                visible.RemoveAt(at);
                visible.Insert(i, target[i]);
            }
        }
    }
}
