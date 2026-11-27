using FluentAssertions;
using RanScheduler.Core.Job;
using RanScheduler.Job;
using System;
using System.Globalization;
using Xunit;

namespace RanScheduler.Core.Tests;

/// <summary>
/// 下次触发时刻的“展示字符串”。
/// </summary>
/// <remarks>
/// cron 计算返回的是瞬间，历史实现直接 <c>DateTimeOffset.ToString()</c>，在 +08 的机器上
/// 会写成 <c>2026/10/31 6:52:10 +00:00</c>——CLI 与日志里读起来就是"比本地慢 8 小时"。
/// 这里钉住：展示字符串必须是本地时区的固定格式，且与 epoch 是同一个瞬间。
/// </remarks>
public class JobNextTriggerDisplayTests
{
    [Fact]
    public void RefreshNextFormatsReadableTimeInLocalZoneWithFixedShape()
    {
        var job = new TimeJob(1, "daily-noon", "0 0 12 * * ?");

        job.NextReadableTriggerTime.Should().MatchRegex(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}$");

        var readable = DateTime.ParseExact(
            job.NextReadableTriggerTime,
            "yyyy-MM-dd HH:mm:ss",
            CultureInfo.InvariantCulture);
        readable.Hour.Should().Be(12);

        // epoch 与展示字符串必须是同一个瞬间：按本地时区展开也该是 12:00
        var fromEpoch = DateTimeOffset.FromUnixTimeMilliseconds(job.NextTriggerTime).ToLocalTime();
        fromEpoch.Hour.Should().Be(12);
        fromEpoch.Date.Should().Be(readable.Date);
    }
}
