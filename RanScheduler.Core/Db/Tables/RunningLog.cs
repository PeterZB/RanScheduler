using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SqlSugar;

namespace RanScheduler.Core.Db.Tables
{
    public class RunningLog
    {
        public long Id { get; set; }
        public long JobId { get; set; }
        public string JobName { get; set; }
        public DateTime StartTime { get; set; }

        /// <summary>
        /// 执行结束时间；未结束的行没有该值，列必须可空。
        /// </summary>
        [SugarColumn(IsNullable = true)]
        public DateTime? EndTime { get; set; }

        public string Message { get; set; }
    }
}
