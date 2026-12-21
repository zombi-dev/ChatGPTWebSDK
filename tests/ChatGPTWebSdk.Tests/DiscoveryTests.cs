using System.Text.Json.Nodes;
using ChatGPTWebSdk.Accounts;
using ChatGPTWebSdk.Conversations;
using ChatGPTWebSdk.Protocol;

namespace ChatGPTWebSdk.Tests;

public sealed class DiscoveryTests
{
    [Theory]
    [InlineData("FREE", AccountPlan.Free)]
    [InlineData("go", AccountPlan.Go)]
    [InlineData("plus", AccountPlan.Plus)]
    [InlineData("pro", AccountPlan.Pro)]
    [InlineData("pro_lite", AccountPlan.ProLite)]
    [InlineData("Pro-Max", AccountPlan.ProMax)]
    [InlineData("proLite", AccountPlan.ProLite)]
    [InlineData("PRO_MAX", AccountPlan.ProMax)]
    [InlineData("enterprise", AccountPlan.Enterprise)]
    [InlineData("business", AccountPlan.Business)]
    [InlineData("team", AccountPlan.Team)]
    [InlineData("edu", AccountPlan.Education)]
    [InlineData("newPro", AccountPlan.Unknown)]
    [InlineData(null, AccountPlan.Unknown)]
    public void PlansPreserveUnknownValues(string? value, AccountPlan plan)
    {
        var data = new JsonObject { ["accounts"] = new JsonArray(new JsonObject { ["id"] = "workspace", ["plan_type"] = value }) };
        var profile = AccountProfile.FromWeb(data);
        Assert.Equal(plan, profile.Plan);
        Assert.Equal(value, profile.RawPlan);
        Assert.DoesNotContain("workspace", profile.ToString());
    }

    [Theory, InlineData(null), InlineData("workspace"), InlineData("default")]
    public void WebDefaultAliasDoesNotMakeOneWorkspaceAmbiguous(string? target)
    {
        var data = JsonFields.Parse("""
        {"accounts":{"default":{"account":{"account_id":"workspace","plan_type":"plus"}},
         "workspace":{"account":{"account_id":"workspace","plan_type":"plus"}}},"account_ordering":["workspace"]}
        """);
        var profile = AccountProfile.FromWeb(data, target);
        Assert.Equal(AccountPlan.Plus, profile.Plan);
        Assert.Equal("workspace", profile.AccountId);
    }

    [Fact]
    public void WorkspaceSelectionNeverMergesBenefits()
    {
        var data = JsonNode.Parse("""
        {"accounts":{"a":{"account":{"account_id":"aa","plan_type":"free","is_deactivated":false}},
         "b":{"account":{"account_id":"bb","plan_type":"pro"},"features":["feature"],"entitlement":{"subscription_plan":"pro_max"}}}}
        """)!;
        Assert.Equal("workspace_required", Assert.Throws<SdkException>(() => AccountProfile.FromWeb(data)).Code);
        Assert.Equal("workspace_unavailable", Assert.Throws<SdkException>(() => AccountProfile.FromWeb(data, "absent")).Code);
        data["default_account_id"] = "aa";
        Assert.False(AccountProfile.FromWeb(data).IsDeactivated);
        Assert.Empty(AccountProfile.FromWeb(data).Features);
        var second = AccountProfile.FromWeb(data,"b");
        Assert.Equal(AccountPlan.ProMax, second.Plan);
        Assert.Contains("feature", second.Features);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"rate_limit":{"primary_window":{"used_percent":-1}}}""")]
    [InlineData("""{"rateLimits":{"secondary":{"usedPercent":"no"}}}""")]
    [InlineData("""{"credits":{"balance":"bad"}}""")]
    public void SparseUsageIsUnavailable(string fixture)
    {
        var report = UsageReport.FromCodex(JsonNode.Parse(fixture));
        Assert.Equal(UsageSource.Unavailable, report.Source);
        Assert.Null(report.CreditBalance);
        Assert.Empty(report.Windows);
    }

    [Fact]
    public void KeepRateWindowsSeparateFromFeatureAllowancesAndEstimates()
    {
        var data = JsonNode.Parse("""
        {"rate_limit":{"primary_window":{"used_percent":0,"limit_window_seconds":3600,"reset_at":1000},"allowed":true},
         "credits":{"balance":"121.25"},"rateLimitsByLimitId":{"review":{"secondary":{"usedPercent":63.25,"windowDurationMins":60}}},
         "limits_progress":[{"feature_name":"pictures","remaining":0},{"feature_name":"unknown","remaining":-1}]}
        """)!;
        var overall = UsageReport.FromCodex(data);
        Assert.True(overall.Allowed);
        Assert.Equal(121.25m, overall.CreditBalance);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1000), Assert.Single(overall.Windows).ResetsAt);
        var review = UsageReport.FromCodex(data, "review");
        Assert.Null(review.Allowed);
        Assert.Null(review.CreditBalance);
        Assert.Equal(63.25, Assert.Single(review.Windows).UsedPercent);
        Assert.Equal(TimeSpan.FromHours(1), review.Windows[0].Duration);
        Assert.Equal(UsageSource.Unavailable, UsageReport.FromCodex(data, "missing").Source);
        Assert.Equal(0, Assert.Single(UsageReport.WebAllowances(data)).Remaining);
        Assert.Equal(UsageSource.Estimated, new TokenUsage(100, null, 1, null).CostSource);
        Assert.Equal(UsageSource.Unavailable, new TokenUsage(100, null, null, null).CostSource);
        Assert.Equal(UsageSource.Reported, new TokenUsage(100, 0, 1, 2).CostSource);
    }

    public static IEnumerable<object[]> Efforts() =>
        from shape in new[] { "thinking_efforts", "supportedReasoningEfforts", "supported_reasoning_levels" }
        from effort in new[] { "none", "minimal", "low", "medium", "high", "xhigh", "extended", "future" }
        select new object[] { shape, effort };

    [Theory, MemberData(nameof(Efforts))]
    public void CatalogReflectsAdvertisedOptions(string field, string effort)
    {
        var entry = new JsonObject { ["slug"] = "future", ["max_tokens"] = 4096 };
        string key = field switch { "thinking_efforts" => "thinking_effort", "supportedReasoningEfforts" => "reasoningEffort", _ => "effort" };
        entry[field] = new JsonArray(new JsonObject { [key] = effort }, effort);
        var model = Assert.Single(ModelInfo.FromWeb(new JsonObject
        {
            ["default_model_slug"] = "future", ["models"] = new JsonArray(entry,
                new JsonObject { ["is_disabled"] = true }, new JsonObject { ["is_active"] = false })
        }));
        Assert.Equal(4096, model.MaxTokens);
        Assert.True(model.IsDefault);
        Assert.Equal(effort, Assert.Single(model.Efforts).Value);
        Assert.Equal(effort, model.Resolve(new(effort)));
        Assert.Null(model.Resolve(null));
        if (effort == "extended") Assert.Equal("extended", model.Resolve(ReasoningEffort.High));
        Assert.Throws<SdkException>(() => model.Resolve(new("other")));
    }

    [Theory]
    [InlineData("my-id", ChatKind.Conversation, "my-id")]
    [InlineData(" https://chatgpt.com/c/abc_2?track=ignore ", ChatKind.Conversation, "abc_2")]
    [InlineData("https://chat.openai.com/share/abc#ignore", ChatKind.Share, "abc")]
    [InlineData("https://CHATGPT.COM/share/abc/", ChatKind.Share, "abc")]
    [InlineData("https://chatgpt.com/g/g-test/c/123", ChatKind.Conversation, "123")]
    [InlineData("https://chatgpt.com/dots/a~b", ChatKind.Dot, "a~b")]
    [InlineData("https://chatgpt.com/dots/abc", ChatKind.Dot, "abc")]
    public void CanonicalChatCodes(string input, ChatKind kind, string id)
    {
        var code = ChatCode.Parse(input);
        Assert.Equal(id, code.Id);
        Assert.Equal(kind, code.Kind);
        Assert.Equal("chatgpt.com", code.Url.Host);
        Assert.Empty(code.Url.Query);
        Assert.Empty(code.Url.Fragment);
        Assert.Equal(code, ChatCode.Parse(code.Url.AbsoluteUri));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("x/y")]
    [InlineData("x\n")]
    [InlineData("x y")]
    [InlineData("..")]
    [InlineData("//chatgpt.com/c/1")]
    [InlineData("https://chatgpt.com.example/c/1")]
    [InlineData("http://chatgpt.com/c/abc")]
    [InlineData("https://chatgpt.com:444/c/abc")]
    [InlineData("https://other@chatgpt.com/c/1")]
    [InlineData("https://chatgpt.com@elsewhere.invalid/c/1")]
    [InlineData("https://chatgpt.com/share/")]
    [InlineData("https://chatgpt.com/c/a/b")]
    [InlineData("https://chatgpt.com/c/a%2Fb")]
    [InlineData("https://chatgpt.com/c/%2e%2e/share/a")]
    [InlineData("https://chatgpt.com/other/../c/a")]
    [InlineData("https://chatgpt.com/dots/~a")]
    [InlineData("https://chatgpt.com/dots/a~~b")]
    [InlineData("https://chatgpt.com/dots/a~b~c")]
    [InlineData("https://chatgpt.com\\c\\a")]
    public void RejectUntrustedOrMalformedLinks(string? input)
    {
        Assert.False(ChatCode.TryParse(input, out var code));
        Assert.Null(code);
    }
}
