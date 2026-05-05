using FluentAssertions;
using FileSentinel.Console.Views;

namespace FileSentinel.Tests;

public class ChatFocusStateTests
{
    [Fact]
    public void BuildEffectiveQuery_ExplicitTargets_LeavesQueryUntouched()
    {
        var result = ChatFocusState.BuildEffectiveQuery(
            "@file:invoice.pdf what is the total?",
            ["invoice.pdf"],
            [],
            ["other.pdf"],
            ["finance"]);

        result.Should().Be("@file:invoice.pdf what is the total?");
    }

    [Fact]
    public void BuildEffectiveQuery_FrozenTargets_PrependsDirectives()
    {
        var result = ChatFocusState.BuildEffectiveQuery(
            "what is the total?",
            [],
            [],
            ["March Bill.png", "April Bill.png"],
            ["utilities"]);

        result.Should().Be("@file:\"March Bill.png\" @file:\"April Bill.png\" #utilities what is the total?");
    }

    [Fact]
    public void GetFocusLabel_FrozenTargets_TakePriorityOverRecentContext()
    {
        var label = ChatFocusState.GetFocusLabel(
            ["March Bill.png"],
            ["utilities"],
            ["other.pdf"]);

        label.Should().Be("Focus: files March Bill.png + tags #utilities (frozen for this chat)");
    }

    [Fact]
    public void GetFocusLabel_RecentContext_ShowsWhenNoFrozenTargets()
    {
        var label = ChatFocusState.GetFocusLabel(
            [],
            [],
            ["faq.pdf", "manual.pdf", "guide.pdf", "notes.pdf"]);

        label.Should().Be("Recent context: faq.pdf, manual.pdf, guide.pdf, +1 more");
    }
}