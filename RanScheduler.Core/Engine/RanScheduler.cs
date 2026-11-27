using RanScheduler.Core.Log;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Engine
{
    public static class RanScheduler
    {
        public static void Start(string configPath) 
        {
            try
            {
                SchedulerEngine engine = new SchedulerEngine(configPath);
                engine.Start();
            }
            catch (Exception ex)
            {
                LoggerManager.LogSystem(LogLevel.Error,"Failed to start RanScheduler.", ex);
                throw;
            }
        }
    }
}
