using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Util
{
    public static class TimeExtensions
    {
        /// <summary>
        /// 转换为 Unix 毫秒时间戳。
        /// </summary>
        /// <param name="time">时间点；其 Offset 会参与换算</param>
        /// <returns>1970-01-01T00:00:00Z 起的毫秒数</returns>
        public static long GetMiliSeconds(this DateTimeOffset time)
        {
            // DateTimeOffset.Ticks 是"挂钟读数"，不含 Offset：直接相减会把时区偏移量加进时间戳
            return time.ToUnixTimeMilliseconds();
        }

        /// <summary>
        /// 转换为 Unix 毫秒时间戳；<see cref="DateTimeKind.Unspecified"/> 按本地时间解释。
        /// </summary>
        /// <param name="time">时间点</param>
        /// <returns>1970-01-01T00:00:00Z 起的毫秒数</returns>
        public static long GetMiliSeconds(this DateTime time)
        {
            return new DateTimeOffset(time).ToUnixTimeMilliseconds();
        }

        /// <summary>
        /// Unix 毫秒时间戳转 UTC 时间。
        /// </summary>
        /// <param name="milliSeconds">1970-01-01T00:00:00Z 起的毫秒数</param>
        /// <returns>对应的 UTC 时间</returns>
        public static DateTime MiliSecondsToDateTime(double milliSeconds)
        {
            return DateTime.UnixEpoch.AddMilliseconds(milliSeconds);
        }

        /// <summary>
        /// Unix 毫秒时间戳转 UTC 时间点。
        /// </summary>
        /// <param name="milliSeconds">1970-01-01T00:00:00Z 起的毫秒数</param>
        /// <returns>对应的 UTC 时间点</returns>
        public static DateTimeOffset MiliSecondsToDateTimeOffset(double milliSeconds)
        {
            return DateTimeOffset.UnixEpoch.AddMilliseconds(milliSeconds);
        }
    }
}
