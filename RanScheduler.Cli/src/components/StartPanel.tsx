import React, { useState, useEffect } from 'react';
import { Box, Text, useApp } from 'ink';
import Spinner from 'ink-spinner';
import { CommandOutput } from './CommandOutput';
import { EngineService, StartPhase } from '../services/engineService';
import { exitWithCommandStatus } from '../services/exitCode';

interface StartPanelProps {
  configFile: string;
}

const STEPS = [
  { key: 'building', label: 'Preparing engine (build from source or extract bundled)' },
  { key: 'spawning', label: 'Spawning engine process' },
  { key: 'waiting', label: 'Waiting for gRPC admin service' },
  { key: 'health', label: 'Health check' },
];

const PHASE_STEP: Record<StartPhase, number> = {
  building: 0,
  spawning: 1,
  waiting: 2,
};

export const StartPanel: React.FC<StartPanelProps> = ({ configFile }) => {
  const { exit } = useApp();
  const [activeStep, setActiveStep] = useState(0);
  const [result, setResult] = useState<{ success: boolean; message: string; node?: any } | null>(null);

  useEffect(() => {
    let cancelled = false;

    async function start() {
      try {
        const node = await EngineService.startNode(configFile, (phase) => {
          if (!cancelled) {
            setActiveStep(PHASE_STEP[phase]);
          }
        });

        if (!cancelled) {
          setActiveStep(STEPS.length);
          setResult({
            success: true,
            message: 'Engine started successfully',
            node,
          });
        }
      } catch (err: any) {
        if (!cancelled) {
          setResult({
            success: false,
            message: err.message,
          });
        }
      }
    }

    start();

    return () => {
      cancelled = true;
    };
  }, [configFile]);

  useEffect(() => {
    if (result) {
      // 失败时多留一会儿，否则错误信息一闪而过；3 秒足够读完一行错误
      setTimeout(() => exitWithCommandStatus(exit, result.success ? 'success' : 'error'), result.success ? 1200 : 3000);
    }
  }, [result, exit]);

  if (result) {
    return (
      <CommandOutput
        title={result.success ? 'Engine Started' : 'Start Failed'}
        status={result.success ? 'success' : 'error'}
        footer={result.success ? 'Engine is running in the background (no extra window)' : undefined}
      >
        <Box flexDirection="column">
          <Text>{result.message}</Text>
          {result.node && (
            <Box marginTop={1} flexDirection="column">
              <Text>  Config: <Text bold>{configFile}</Text></Text>
              {/memory\.ya?ml$/i.test(configFile) && (
                <Text dimColor>  内存模式：任务只存在进程内，重启即丢；要持久化请用 rs start config/single.yaml</Text>
              )}
              <Text>  Node ID: <Text bold>{result.node.nodeId}</Text></Text>
              <Text>  Port: <Text bold>{result.node.port}</Text></Text>
              <Text>  Admin Port: <Text bold>{result.node.adminPort}</Text></Text>
              <Text>  PID: <Text bold>{result.node.pid}</Text></Text>
              <Text>  Log: <Text dimColor>{result.node.logFile}</Text></Text>
              <Box marginTop={1} flexDirection="column">
                <Text>  Next: <Text bold>rs status</Text> · <Text bold>rs logs --plain --seconds 5</Text> · <Text bold>rs task list</Text></Text>
                <Text dimColor>  开发模式等价写法：npm run dev -- status</Text>
              </Box>
            </Box>
          )}
        </Box>
      </CommandOutput>
    );
  }

  return (
    <CommandOutput title="Starting Engine" status="info">
      <Box flexDirection="column">
        <Text>Config: <Text bold>{configFile}</Text></Text>
        <Box marginTop={1} flexDirection="column">
          {STEPS.map((step, index) => {
            const done = index < activeStep;
            const current = index === activeStep;

            return (
              <Box key={step.key}>
                <Text color={done ? 'green' : current ? 'cyan' : 'gray'}>
                  {done ? '✓' : current ? <Spinner type="dots" /> : '·'}
                </Text>
                <Text dimColor={!done && !current}> {step.label}</Text>
              </Box>
            );
          })}
        </Box>
      </Box>
    </CommandOutput>
  );
};
