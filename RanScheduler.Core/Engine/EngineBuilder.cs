using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Core.Engine
{
    public class EngineBuilder
    {
        //Log Config
        //RunMode
        private EngineRunMode _runMode = EngineRunMode.Memory;
        public EngineBuilder() { }
        public EngineBuilder AddLogProvider() {
            return this;
        }
        public EngineBuilder SetConfig()
        {
            return this;
        }
        public EngineBuilder RunMode(EngineRunMode mode) 
        {
            _runMode = mode;
            return this;
        }
        public IEngine StartAsync() 
        {
            IEngine engine = new AbstractEngine();
            engine.RunMode = _runMode;
            return engine;
        }
    }
}
