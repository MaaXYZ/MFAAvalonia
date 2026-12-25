using MFAAvalonia.ViewModels.Other;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using Xunit;

namespace MFAAvalonia.Core.Tests
{
    public class InstanceTabGroupingTests
    {
        private static TabGroupDefinition Group(string name, params string[] ids)
            => new() { Name = name, InstanceIds = ids.ToList() };

        private static List<TabGroupDefinition> TwoGroups()
            => [Group("一组", "a", "d"), Group("二组", "c", "e")];

        private static void AssertSameGroups(IEnumerable<TabGroupDefinition> expected, IEnumerable<TabGroupDefinition> actual)
        {
            Assert.Equal(expected.Select(g => g.Name), actual.Select(g => g.Name));
            Assert.Equal(expected.Select(g => (IReadOnlyCollection<string>)g.InstanceIds), actual.Select(g => (IReadOnlyCollection<string>)g.InstanceIds));
        }

        // ---- 分组名前缀：只在第一次没有分组配置时，用它给现有的实例自动分一遍组

        [Theory]
        [InlineData("一组-队长", "一组")]
        [InlineData("二组-队员1", "二组")]
        [InlineData("a-b-c", "a")]
        [InlineData(" 一组 -队长", "一组")]
        [InlineData("其他任务", InstanceTabGrouping.UngroupedKey)]
        [InlineData("-x", InstanceTabGrouping.UngroupedKey)]
        [InlineData("", InstanceTabGrouping.UngroupedKey)]
        [InlineData("   ", InstanceTabGrouping.UngroupedKey)]
        [InlineData(null, InstanceTabGrouping.UngroupedKey)]
        [InlineData("*-x", InstanceTabGrouping.UngroupedKey)]
        public void GetGroupKey_SplitsAtFirstHyphen(string? name, string expected)
        {
            Assert.Equal(expected, InstanceTabGrouping.GetGroupKey(name));
        }

        [Fact]
        public void LazyLoadingInsertsOnlyMissingTabsAndKeepsSelectionContainer()
        {
            var tabs = new ObservableCollection<string> { "active", "last" };
            var changes = new List<NotifyCollectionChangedAction>();
            tabs.CollectionChanged += (_, change) => changes.Add(change.Action);
            var desired = new[] { "first", "active", "next", "last" };
            InstanceTabGrouping.SyncVisible(tabs, desired);
            InstanceTabGrouping.SyncVisible(tabs, desired);
            Assert.Equal(desired, tabs);
            Assert.Equal(new[] { NotifyCollectionChangedAction.Add, NotifyCollectionChangedAction.Add }, changes);
        }

        [Fact]
        public void SeedFromNames_OneGroupPerPrefix_InFirstAppearanceOrder_WithoutNamesMissingAHyphen()
        {
            var seed = InstanceTabGrouping.SeedFromNames(
                [("a", "一组-队长"), ("b", "其他任务"), ("c", "二组-队长"), ("d", "一组-队员1"), ("e", "二组-队员1"), ("f", "-x")]);

            Assert.Equal(new[] { "一组", "二组" }, seed.Select(g => g.Name));
            Assert.Equal(new[] { "a", "d" }, seed[0].InstanceIds);
            Assert.Equal(new[] { "c", "e" }, seed[1].InstanceIds);
        }

        [Fact]
        public void SeedFromNames_WithNoPrefixedNames_IsEmpty()
        {
            Assert.Empty(InstanceTabGrouping.SeedFromNames([("a", "其他任务"), ("b", null)]));
        }

        // ---- 每个实例属于哪个组

        [Fact]
        public void GroupOf_ReturnsTheGroupTheInstanceIsAssignedTo_ElseUngrouped()
        {
            var groups = TwoGroups();

            Assert.Equal("一组", InstanceTabGrouping.GroupOf("a", groups));
            Assert.Equal("二组", InstanceTabGrouping.GroupOf("e", groups));
            Assert.Equal(InstanceTabGrouping.UngroupedKey, InstanceTabGrouping.GroupOf("zz", groups));
            Assert.Equal(InstanceTabGrouping.UngroupedKey, InstanceTabGrouping.GroupOf("a", []));
        }

        // ---- 增删改分组

        [Fact]
        public void AddGroup_AppendsTheTrimmedName()
        {
            var groups = TwoGroups();

            Assert.True(InstanceTabGrouping.AddGroup(groups, "  三组 "));

            Assert.Equal(new[] { "一组", "二组", "三组" }, groups.Select(g => g.Name));
            Assert.Empty(groups[2].InstanceIds);
        }

        [Theory]
        [InlineData("二组")]
        [InlineData(" 二组 ")]
        [InlineData("   ")]
        [InlineData("")]
        [InlineData(null)]
        public void AddGroup_RejectsEmptyAndDuplicateNames(string? name)
        {
            var groups = TwoGroups();

            Assert.False(InstanceTabGrouping.AddGroup(groups, name));

            AssertSameGroups(TwoGroups(), groups);
        }

        [Fact]
        public void RenameGroup_KeepsPositionAndMembers()
        {
            var groups = TwoGroups();

            Assert.True(InstanceTabGrouping.RenameGroup(groups, "二组", " 第二组 "));

            AssertSameGroups([Group("一组", "a", "d"), Group("第二组", "c", "e")], groups);
        }

        [Theory]
        [InlineData("二组", "一组")]
        [InlineData("二组", "一组 ")]
        [InlineData("不存在", "随便")]
        [InlineData("二组", " ")]
        [InlineData("二组", null)]
        public void RenameGroup_RejectsDuplicatesMissingGroupsAndEmptyNames(string oldName, string? newName)
        {
            var groups = TwoGroups();

            Assert.False(InstanceTabGrouping.RenameGroup(groups, oldName, newName));

            AssertSameGroups(TwoGroups(), groups);
        }

        [Fact]
        public void RemoveGroup_DropsIt_AndLeavesTheOthersAlone()
        {
            var groups = TwoGroups();

            Assert.True(InstanceTabGrouping.RemoveGroup(groups, "一组"));
            Assert.False(InstanceTabGrouping.RemoveGroup(groups, "一组"));

            AssertSameGroups([Group("二组", "c", "e")], groups);
            Assert.Equal(InstanceTabGrouping.UngroupedKey, InstanceTabGrouping.GroupOf("a", groups));
        }

        // ---- 把实例放进分组

        [Fact]
        public void Assign_PutsTheInstanceInTheTargetGroupOnly()
        {
            var groups = TwoGroups();

            Assert.True(InstanceTabGrouping.Assign(groups, "c", "一组"));

            AssertSameGroups([Group("一组", "a", "d", "c"), Group("二组", "e")], groups);
        }

        [Fact]
        public void Assign_ToUngrouped_TakesItOutOfEveryGroup()
        {
            var groups = TwoGroups();

            Assert.True(InstanceTabGrouping.Assign(groups, "d", InstanceTabGrouping.UngroupedKey));
            Assert.False(InstanceTabGrouping.Assign(groups, "d", InstanceTabGrouping.UngroupedKey));

            AssertSameGroups([Group("一组", "a"), Group("二组", "c", "e")], groups);
        }

        [Fact]
        public void Assign_WhenNothingChanges_ReturnsFalse()
        {
            var groups = TwoGroups();

            Assert.False(InstanceTabGrouping.Assign(groups, "a", "一组"));

            AssertSameGroups(TwoGroups(), groups);
        }

        [Fact]
        public void Assign_ToAGroupThatDoesNotExist_ReturnsFalseAndChangesNothing()
        {
            var groups = TwoGroups();

            Assert.False(InstanceTabGrouping.Assign(groups, "a", "不存在"));

            AssertSameGroups(TwoGroups(), groups);
        }

        [Fact]
        public void ForgetInstances_DropsIdsThatAreNoLongerKnown()
        {
            var groups = TwoGroups();

            InstanceTabGrouping.ForgetInstances(groups, ["a", "c", "e"]);

            AssertSameGroups([Group("一组", "a"), Group("二组", "c", "e")], groups);
        }

        // ---- 存取

        [Fact]
        public void Groups_RoundTripThroughJson()
        {
            var groups = TwoGroups();

            var json = InstanceTabGrouping.SerializeGroups(groups);
            var back = InstanceTabGrouping.ParseGroups(json);

            Assert.Contains("\"Name\":\"一组\"", json);
            Assert.Contains("\"InstanceIds\"", json);
            AssertSameGroups(groups, back);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("not json")]
        [InlineData("{}")]
        public void ParseGroups_OfUnusableInput_IsEmpty(string? json)
        {
            Assert.Empty(InstanceTabGrouping.ParseGroups(json));
        }

        // ---- 过滤与顺序映射

        [Theory]
        [InlineData(InstanceTabGrouping.AllKey, "二组", true)]
        [InlineData("二组", "二组", true)]
        [InlineData("一组", "二组", false)]
        [InlineData(null, "二组", false)]
        [InlineData("", "二组", false)]
        public void IsVisible_OnlyForAllOrTheSameGroup(string? active, string group, bool expected)
        {
            Assert.Equal(expected, InstanceTabGrouping.IsVisible(active, group));
        }

        [Theory]
        [InlineData("二组", "二组")]
        [InlineData(InstanceTabGrouping.AllKey, InstanceTabGrouping.AllKey)]
        [InlineData("三组", InstanceTabGrouping.AllKey)]
        [InlineData(null, InstanceTabGrouping.AllKey)]
        [InlineData("", InstanceTabGrouping.AllKey)]
        public void NormalizeActiveKey_FallsBackToAllWhenTheSavedGroupIsGone(string? saved, string expected)
        {
            Assert.Equal(expected, InstanceTabGrouping.NormalizeActiveKey(saved, ["一组", "二组"]));
        }

        // ---- 切到某个分组时该选中哪个标签

        private sealed class FakeTab(string id)
        {
            public string Id { get; } = id;
        }

        private static FakeTab? Pick(string key, FakeTab? current, FakeTab? remembered, params FakeTab[] tabs)
        {
            return InstanceTabGrouping.PickTabForGroup(key, TwoGroups(), current, remembered, tabs, t => t.Id);
        }

        [Fact]
        public void PickTabForGroup_KeepsTheCurrentTab_WhenItIsVisibleInTheGroup()
        {
            var a = new FakeTab("a");
            var c = new FakeTab("c");

            Assert.Same(a, Pick("一组", a, null, a, c)); // 当前标签就在这个分组里
            Assert.Same(c, Pick(InstanceTabGrouping.AllKey, c, a, a, c)); // 切到「全部」：谁都看得见，保持不变
        }

        [Fact]
        public void PickTabForGroup_UsesTheRememberedTab_IfItIsStillOpenAndInTheGroup()
        {
            var a = new FakeTab("a");
            var d = new FakeTab("d");
            var c = new FakeTab("c");

            // 当前标签 c 在「二组」，切到「一组」：上次停在 d 就选 d，而不是组里排第一的 a
            Assert.Same(d, Pick("一组", c, d, a, d, c));
        }

        [Fact]
        public void PickTabForGroup_IgnoresARememberedTabThatWasMovedToAnotherGroup()
        {
            // 上次在「一组」停的是 d，后来 d 被移到了「二组」：再点「一组」不能跟着 d 跳到「二组」去
            var groups = new List<TabGroupDefinition> { Group("一组", "a"), Group("二组", "c", "e", "d") };
            var a = new FakeTab("a");
            var d = new FakeTab("d");
            var c = new FakeTab("c");

            var picked = InstanceTabGrouping.PickTabForGroup("一组", groups, c, d, [a, d, c], t => t.Id);

            Assert.Same(a, picked);
        }

        [Fact]
        public void PickTabForGroup_IgnoesARememberedTabThatIsNoLongerOpen()
        {
            // 上次停在 d，d 已经关掉了：不能把一个不在标签栏里的标签选回来
            var a = new FakeTab("a");

            Assert.Same(a, Pick("一组", null, new FakeTab("d"), a));
        }

        [Fact]
        public void PickTabForGroup_PicksTheFirstTabOfTheGroup_OrNothingWhenTheGroupIsEmpty()
        {
            var c = new FakeTab("c");
            var x = new FakeTab("x");

            Assert.Same(c, Pick("二组", null, null, x, c)); // 「二组」里排在最前的是 c（x 没分组）
            Assert.Null(Pick("一组", null, null, c, x)); // 「一组」里一个打开的实例都没有
        }

        // ---- 每个分组上次停在哪个实例（跨重启保存）

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("not json")]
        [InlineData("[1,2]")]
        [InlineData("{\"一组\":123}")]
        public void ParseLastActive_OfUnusableInput_IsEmpty(string? json)
        {
            Assert.Empty(InstanceTabGrouping.ParseLastActive(json));
        }

        [Fact]
        public void LastActive_RoundTripsThroughJson_IncludingUngrouped_AndDropsUnusableEntries()
        {
            var last = new Dictionary<string, string>
            {
                ["二组"] = "c",
                [InstanceTabGrouping.UngroupedKey] = "x",
                ["一组"] = "a",
                [""] = "junk", // 键是空的
                [InstanceTabGrouping.AllKey] = "junk", // 「全部」不是一个可以停留的分组
                ["三组"] = "", // 值是空的
            };

            var back = InstanceTabGrouping.ParseLastActive(InstanceTabGrouping.SerializeLastActive(last));

            Assert.Equal(new[] { "x", "a", "c" }, back.Values.ToList());
            Assert.Equal("a", back["一组"]);
            Assert.Equal("x", back[InstanceTabGrouping.UngroupedKey]);
            Assert.False(back.ContainsKey(InstanceTabGrouping.AllKey));
            Assert.False(back.ContainsKey("三组"));

            // 再写出来的只剩有用的，键按先后排好，写进配置文件的内容才是稳定的
            var json = InstanceTabGrouping.SerializeLastActive(back);
            Assert.Equal("{\"\\u0001\":\"x\",\"一组\":\"a\",\"二组\":\"c\"}", json);

            // 内容没变，写出来的也没变
            Assert.Equal(json, InstanceTabGrouping.SerializeLastActive(InstanceTabGrouping.ParseLastActive(json)));
        }

        [Fact]
        public void PruneLastActive_DropsAGroupThatIsGone_AndAnInstanceThatWasMovedToAnotherGroup()
        {
            var last = new Dictionary<string, string>
            {
                ["一组"] = "a", // 留着
                ["二组"] = "d", // d 在「一组」：这条记录已经对不上了
                ["三组"] = "a", // 分组被删了
                [InstanceTabGrouping.UngroupedKey] = "x", // 留着（x 没分组）
            };

            var removed = InstanceTabGrouping.PruneLastActive(last, TwoGroups(), ["a", "c", "d", "e", "x"]);

            Assert.Equal(2, removed);
            Assert.Equal(new[] { InstanceTabGrouping.UngroupedKey, "一组" }, last.Keys.OrderBy(key => key, StringComparer.Ordinal));
        }

        [Fact]
        public void PruneLastActive_DropsAnInstanceThatIsNoLongerKnown()
        {
            var last = new Dictionary<string, string>
            {
                ["一组"] = "zz", // 实例没了
                ["二组"] = "c", // 留着
                [InstanceTabGrouping.UngroupedKey] = "gone", // 实例没了
            };

            var removed = InstanceTabGrouping.PruneLastActive(last, TwoGroups(), ["a", "c", "d", "e"]);

            Assert.Equal(2, removed);
            Assert.Equal("c", Assert.Single(last).Value);
        }

        [Fact]
        public void PruneLastActive_KeepsEverythingThatStillAddsUp()
        {
            var last = new Dictionary<string, string> { ["一组"] = "a", ["二组"] = "e" };

            Assert.Equal(0, InstanceTabGrouping.PruneLastActive(last, TwoGroups(), ["a", "e"]));
            Assert.Equal(2, last.Count);
        }

        [Fact]
        public void ApplyVisibleOrder_SwapsOnlyTheSlotsOfVisibleItems()
        {
            var master = new List<string> { "A", "X", "B", "Y", "C" };

            InstanceTabGrouping.ApplyVisibleOrder(master, new[] { "Y", "X" });

            Assert.Equal(new[] { "A", "Y", "B", "X", "C" }, master);
        }

        [Fact]
        public void ApplyVisibleOrder_LeavesMasterAloneWhenNothingMoved()
        {
            var master = new List<string> { "A", "X", "B", "Y", "C" };

            InstanceTabGrouping.ApplyVisibleOrder(master, new[] { "X", "Y" });

            Assert.Equal(new[] { "A", "X", "B", "Y", "C" }, master);
        }

        [Fact]
        public void ApplyVisibleOrder_WithEverythingVisible_TakesTheVisibleOrder()
        {
            var master = new List<string> { "A", "B", "C" };

            InstanceTabGrouping.ApplyVisibleOrder(master, new[] { "C", "A", "B" });

            Assert.Equal(new[] { "C", "A", "B" }, master);
        }

        [Fact]
        public void ApplyVisibleOrder_WithEmptyVisibleOrder_DoesNothing()
        {
            var master = new List<string> { "A", "B" };

            InstanceTabGrouping.ApplyVisibleOrder(master, Array.Empty<string>());

            Assert.Equal(new[] { "A", "B" }, master);
        }

        [Fact]
        public void ApplyVisibleOrder_WithAnItemMissingFromMaster_Throws()
        {
            var master = new List<string> { "A", "X" };

            Assert.Throws<ArgumentException>(
                () => InstanceTabGrouping.ApplyVisibleOrder(master, new[] { "X", "Z" }));
            Assert.Equal(new[] { "A", "X" }, master);
        }

        [Theory]
        [InlineData(new[] { 5, 0, 1, 2, 3, 4 })] // 把最后一个拖到最前面（出过问题的就是这种拖法）
        [InlineData(new[] { 1, 2, 3, 4, 5, 0 })] // 把第一个拖到最后面
        [InlineData(new[] { 0, 3, 1, 2, 4, 5 })] // 从中间往前挪
        [InlineData(new[] { 0, 1, 2, 3, 4, 5 })] // 没动
        public void ApplyVisibleOrder_OnAnObservableCollection_EveryStepKeepsTheSameItems(int[] dragged)
        {
            var master = new ObservableCollection<string>(Enumerable.Range(0, 6).Select(i => "t" + i));
            var expected = dragged.Select(i => "t" + i).ToList();
            var visible = new ObservableCollection<string>(master);
            var consistent = true;
            var steps = 0;
            master.CollectionChanged += (_, _) =>
            {
                steps++;
                // 每一步之后都还是原来那 6 项，不多不少
                consistent &= master.Distinct().Count() == 6;
                // 模拟「Tabs 一变就刷新可见标签」：照着中间状态也得能算得下去
                InstanceTabGrouping.SyncVisible(visible, master.ToList());
            };

            InstanceTabGrouping.ApplyVisibleOrder(master, expected);

            Assert.Equal(expected, master);
            Assert.True(consistent, "写回顺序的过程中 Tabs 不能出现重复或缺项");
            Assert.Equal(expected, visible);
            var moved = !dragged.SequenceEqual(Enumerable.Range(0, 6));
            Assert.True(moved ? steps > 0 : steps == 0, moved ? "顺序变了就该有变化通知" : "顺序没变就不该有任何变化通知");
        }

        [Fact]
        public void SyncVisible_BringsTheVisibleListToTheDesiredOne()
        {
            var plain = new List<string> { "A", "B", "C" };
            InstanceTabGrouping.SyncVisible(plain, new[] { "C", "D", "A" });
            Assert.Equal(new[] { "C", "D", "A" }, plain);

            var observable = new ObservableCollection<string> { "A", "B", "C" };
            InstanceTabGrouping.SyncVisible(observable, new[] { "C", "D", "A" });
            Assert.Equal(new[] { "C", "D", "A" }, observable);
        }

        [Fact]
        public void SyncVisible_WhenOnlyTheOrderChanged_RaisesMoveEventsOnly()
        {
            // 还在显示的标签只挪位置：标签容器得以保留，不会先删掉再建一个
            var visible = new ObservableCollection<string> { "A", "B", "C", "D" };
            var actions = new List<NotifyCollectionChangedAction>();
            visible.CollectionChanged += (_, e) => actions.Add(e.Action);

            InstanceTabGrouping.SyncVisible(visible, new[] { "D", "B", "A", "C" });

            Assert.Equal(new[] { "D", "B", "A", "C" }, visible);
            Assert.NotEmpty(actions);
            Assert.All(actions, action => Assert.Equal(NotifyCollectionChangedAction.Move, action));
        }

        [Fact]
        public void SyncVisible_ToleratesDuplicatesAndLeftoversInTheVisibleList()
        {
            // A、B 各多了一份，C 是已经不在目标里的
            var visible = new ObservableCollection<string> { "A", "B", "A", "C", "B" };

            InstanceTabGrouping.SyncVisible(visible, new[] { "B", "A", "D" });

            Assert.Equal(new[] { "B", "A", "D" }, visible);
        }

        [Fact]
        public void SyncVisible_ToleratesDuplicatesInTheDesiredList()
        {
            var visible = new ObservableCollection<string> { "A", "B" };

            InstanceTabGrouping.SyncVisible(visible, new[] { "B", "A", "B", "A" });

            Assert.Equal(new[] { "B", "A" }, visible);
        }
    }
}
