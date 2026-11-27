using FluentAssertions;
using RanScheduler.Core.Job;
using RanScheduler.Core.Util;
using RanScheduler.Job;
using System;
using Xunit;

namespace RanScheduler.Core.Tests
{
    /// <summary>
    /// 调度时间语义：NextTriggerTime 是真实 Unix 毫秒时间戳，而 cron 按机器本地时区解释。
    /// </summary>
    [Collection("StaticStateTests")]
    public class SchedulingTimeTests
    {
        [Fact]
        public void GetMiliSeconds_ShouldAccountForOffset()
        {
            var instant = new DateTimeOffset(2026, 9, 10, 12, 0, 0, TimeSpan.FromHours(8));

            instant.GetMiliSeconds().Should().Be(instant.ToUnixTimeMilliseconds());
            instant.GetMiliSeconds().Should().Be(
                new DateTimeOffset(2026, 9, 10, 4, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds());
        }

        [Fact]
        public void MiliSecondsToDateTimeOffset_ShouldRoundTripUtcInstants()
        {
            var instant = DateTimeOffset.UtcNow;

            TimeExtensions.MiliSecondsToDateTimeOffset(instant.GetMiliSeconds())
                .Should().BeCloseTo(instant, TimeSpan.FromMilliseconds(1));
        }

        [Fact]
        public void RefreshNext_ShouldStoreTrueInstantForLocalCronTime()
        {
            // 每年 1 月 1 日 12:00（CronExpression.TimeZone 默认机器本地时区）
            var job = new TimeJob(7_001, "YearlyNoon", "0 0 12 1 1 ?", _ => new JobExecuteResult { IsSuccess = true });

            var next = TimeExtensions.MiliSecondsToDateTimeOffset(job.NextTriggerTime).ToLocalTime();

            next.Hour.Should().Be(12);
            next.Minute.Should().Be(0);
            next.Day.Should().Be(1);
            next.Month.Should().Be(1);
            TimeExtensions.MiliSecondsToDateTimeOffset(job.NextTriggerTime).Should().BeAfter(DateTimeOffset.UtcNow);
        }
    }
}
