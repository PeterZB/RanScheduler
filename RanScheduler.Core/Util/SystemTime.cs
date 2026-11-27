using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Util
{
    public static class SystemTime
    {
        public static Func<DateTimeOffset> UtcNow = () => DateTimeOffset.UtcNow;
        public static Func<DateTimeOffset> Now = () => DateTimeOffset.Now;
    }
}
