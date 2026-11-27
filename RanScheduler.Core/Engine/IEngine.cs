using RanScheduler.Core.Job;
using RanScheduler.Job;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Engine
{
    public interface IEngine
    {
        EngineRunMode RunMode { get; set; }
        IJobReader JobReader { get; }
        void Start();
        Task StopAsync();
        Task AddJob(IJob job);
        Task RemoveJob(IJob job);
        Task UpdateJob(IJob job);
    }
}
