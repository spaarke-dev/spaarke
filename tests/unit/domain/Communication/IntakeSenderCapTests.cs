using FluentAssertions;
using Sprk.Bff.Api.Services.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Communication;

/// <summary>The email door's pure rules (spaarke-intake-pipeline-r1 task 040): the per-sender daily cap (NFR-04) and automatic mail.</summary>
public sealed class IntakeSenderCapTests
{
    [Theory]
    [InlineData(19, 19, 20, false)]
    [InlineData(20, 20, 20, true)]
    [InlineData(21, 30, 20, true)]
    [InlineData(0, IntakeMailboxStep.MaxEmailsRead, 20, true)] // more mail than can be counted
    [InlineData(0, IntakeMailboxStep.MaxEmailsRead - 1, 20, false)]
    public void TheCapIsReached_AtTheCap_OrWhenTheMailCannotBeCounted(int runs, int emails, int cap, bool over) =>
        IntakeMailboxStep.IsOverCap(runs, emails, cap).Should().Be(over);

    [Fact]
    public void OneSender_IsOneSender_WhateverTheCase()
    {
        IntakeMailboxStep.SenderHash(" Ann@Firm.Example ").Should().Be(IntakeMailboxStep.SenderHash("ann@firm.example"));
        IntakeMailboxStep.SenderHash("ann@firm.example").Should().NotBe(IntakeMailboxStep.SenderHash("bob@firm.example")).And.NotContain("ann");
        IntakeMailboxStep.NormalizeSender(null).Should().Be("unknown");
    }

    [Theory]
    [InlineData("Auto-Submitted", "auto-generated", true)]
    [InlineData("auto-submitted", "Auto-Replied; owner-email=x", true)]
    [InlineData("Auto-Submitted", "no", false)]
    [InlineData("X-Autorespond", "", true)]
    [InlineData("Return-Path", "<>", true)]
    [InlineData("Return-Path", "<ann@firm.example>", false)]
    [InlineData("Subject", "Automatic reply: NDA", false)] // never by the subject
    public void AutomaticMail_IsToldByItsHeaders(string name, string value, bool automatic) =>
        IntakeMailboxStep.IsAutomatic([(name, value)]).Should().Be(automatic);
}
