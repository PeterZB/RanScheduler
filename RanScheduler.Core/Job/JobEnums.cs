using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Job
{
    public enum JobType
    {
        Memory,
        Dll,
        Http,
        Mqtt,
        PythonScript,
        JavaScript,
        Java,
        Go,
    }
    public enum RunType
    {
        Once,
        Cron,
    }
}
