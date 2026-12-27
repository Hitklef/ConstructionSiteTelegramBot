using System.Text.Json;
using IBK.Bots.Core.Abstractions.MiniApp;

namespace IBK.Bots.MiniApp.Tests;

/// <summary>
/// What a form sent back, read as values (plan/20 revision 2026-10-06). The page is a webview on somebody's phone,
/// so the reader is built for the answer that is not what the page would have sent: not JSON, no form name, the
/// wrong shape under a key, more bytes than Telegram carries — each is nothing, never an exception.
/// </summary>
public sealed class FormAnswerTests
{
    [Fact]
    public void TheValuesComeBackByKindAndTheRestIsNothing()
    {
        MiniAppFormAnswer? answer = MiniAppFormAnswer.Parse(
            """{"form":"person","values":{"name":"  Олег Новак ","phone":"","roles":["foreman","office",""],"all":true,"objects":[12,"7"],"lang":"uk","extra":{"a":1}}}""");

        Assert.NotNull(answer);
        Assert.Equal("person", answer.Form);
        Assert.Equal("Олег Новак", answer.Text("name"));
        Assert.Null(answer.Text("phone"));
        Assert.Null(answer.Text("missing"));
        Assert.Null(answer.Text("extra"));
        Assert.Equal(["foreman", "office"], answer.List("roles"));
        Assert.Equal(["7"], answer.List("objects"));
        Assert.Empty(answer.List("name"));
        Assert.True(answer.Flag("all"));
        Assert.False(answer.Flag("lang"));
        Assert.False(answer.Flag("missing"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{not json")]
    [InlineData("[1,2]")]
    [InlineData("""{"values":{}}""")]
    [InlineData("""{"form":"","values":{}}""")]
    [InlineData("""{"form":"person"}""")]
    [InlineData("""{"form":"person","values":[]}""")]
    public void WhatIsNotAnAnswerIsNothing(string data) => Assert.Null(MiniAppFormAnswer.Parse(data));

    /// <summary>Telegram carries 4096 bytes; a payload past that is not one Telegram would have delivered.</summary>
    [Fact]
    public void APayloadPastTelegramsLimitIsNothing()
    {
        string within = JsonSerializer.Serialize(new { form = "person", values = new { name = new string('a', 4000) } });
        string beyond = JsonSerializer.Serialize(new { form = "person", values = new { name = new string('a', 4100) } });

        Assert.NotNull(MiniAppFormAnswer.Parse(within));
        Assert.Null(MiniAppFormAnswer.Parse(beyond));
    }
}
