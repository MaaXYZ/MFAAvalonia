using MFAAvalonia.ViewModels.Other;
using System;
using System.Collections.Generic;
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
    }
}
