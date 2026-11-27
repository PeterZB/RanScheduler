import React, { useState } from 'react';
import { Box, Text, useInput } from 'ink';
import SelectInput from 'ink-select-input';
import TextInput from 'ink-text-input';
import { sanitizePastedText } from '../services/paste';
import Spinner from 'ink-spinner';
import { ConfigService } from '../services/configService';
import { EngineService } from '../services/engineService';
import { CommandOutput } from './CommandOutput';

type WizardStep = 'mode' | 'nodes' | 'db' | 'confirm' | 'starting' | 'done';

const STEPS: { key: WizardStep; label: string }[] = [
  { key: 'mode', label: 'Mode' },
  { key: 'nodes', label: 'Nodes' },
  { key: 'db', label: 'Database' },
  { key: 'confirm', label: 'Confirm' },
  { key: 'starting', label: 'Start' },
];

interface WizardProps {
  onExit?: () => void;
  onComplete?: () => void;
}

export const Wizard: React.FC<WizardProps> = ({ onExit, onComplete }) => {
  const [step, setStep] = useState<WizardStep>('mode');
  const [mode, setMode] = useState<string>('');
  const [nodeCount, setNodeCount] = useState<string>('3');
  const [basePort, setBasePort] = useState<string>('5001');
  const [dbConnStr, setDbConnStr] = useState<string>('');
  const [error, setError] = useState('');
  const [result, setResult] = useState<string>('');

  const currentStepIndex = STEPS.findIndex((s) => s.key === step);

  const modeItems = [
    { label: 'Single Node  - One engine with database persistence', value: 'single' },
    { label: 'Memory Only  - Lightweight, no database required', value: 'memory' },
    { label: 'Distributed  - Multi-node cluster with leader election', value: 'distributed' },
  ];

  const handleModeSelect = (item: any) => {
    setMode(item.value);
    if (item.value === 'memory') {
      setStep('confirm');
    } else {
      setStep('nodes');
    }
  };

  useInput((input: string, key: any) => {
    if ((step === 'nodes' || step === 'confirm') && (input === 's' || input === 'S')) {
      handleStart();
    }
    if (key.escape) {
      onExit?.();
    }
  });

  const handleStart = async () => {
    setStep('starting');
    try {
      ConfigService.ensureConfigDir();

      if (mode === 'distributed') {
        const configs = ConfigService.generateClusterConfig(
          parseInt(nodeCount),
          parseInt(basePort),
          dbConnStr
        );
        configs.forEach((cfg, idx) => {
          ConfigService.saveConfig(`node${idx + 1}.yaml`, cfg);
        });

        for (let i = 1; i <= parseInt(nodeCount); i++) {
          await EngineService.startNode(`node${i}.yaml`);
        }
        setResult(`Started ${nodeCount} nodes (cluster)`);
      } else if (mode === 'single') {
        ConfigService.saveConfig('single.yaml', ConfigService.generateSingleConfig(dbConnStr));
        await EngineService.startNode('single.yaml');
        setResult('Started single node');
      } else {
        ConfigService.saveConfig('memory.yaml', ConfigService.generateMemoryConfig());
        await EngineService.startNode('memory.yaml');
        setResult('Started memory node');
      }

      setStep('done');
      setTimeout(() => onComplete?.(), 2000);
    } catch (err: any) {
      setError(err.message);
      setStep('confirm');
    }
  };

  const StepIndicator = () => (
    <Box marginBottom={1}>
      {STEPS.map((s, i) => (
        <Box key={s.key}>
          <Text color={i < currentStepIndex ? 'green' : i === currentStepIndex ? 'cyan' : 'gray'}>
            {i < currentStepIndex ? '✓' : i === currentStepIndex ? '●' : '○'} {s.label}
          </Text>
          {i < STEPS.length - 1 && <Text dimColor> → </Text>}
        </Box>
      ))}
    </Box>
  );

  if (step === 'done') {
    return (
      <CommandOutput title="Setup Complete" status="success" footer="Engine is running in the background">
        <Text>{result}</Text>
      </CommandOutput>
    );
  }

  return (
    <Box flexDirection="column" padding={1}>
      <Text bold color="cyan">RanScheduler Setup Wizard</Text>
      <StepIndicator />

      {step === 'mode' && (
        <Box flexDirection="column" marginTop={1}>
          <Text>Select deployment mode:</Text>
          <Box marginTop={1}>
            <SelectInput items={modeItems} onSelect={handleModeSelect} />
          </Box>
        </Box>
      )}

      {step === 'nodes' && mode === 'distributed' && (
        <Box flexDirection="column" marginTop={1}>
          <Text bold>Cluster Configuration</Text>
          <Box marginTop={1}>
            <Text>Node count: </Text>
            <TextInput value={nodeCount} onChange={(v) => setNodeCount(sanitizePastedText(v))} />
          </Box>
          <Box marginTop={1}>
            <Text>Base port:  </Text>
            <TextInput value={basePort} onChange={(v) => setBasePort(sanitizePastedText(v))} />
          </Box>
          <Box marginTop={1}>
            <Text>MySQL conn: </Text>
            <TextInput value={dbConnStr} onChange={(v) => setDbConnStr(sanitizePastedText(v))} />
          </Box>
          <Box marginTop={1}>
            <Text color="green">Press S to start</Text>
            <Text dimColor>  |  ESC to cancel</Text>
          </Box>
        </Box>
      )}

      {step === 'nodes' && mode === 'single' && (
        <Box flexDirection="column" marginTop={1}>
          <Text bold>Database Configuration</Text>
          <Box marginTop={1}>
            <Text>MySQL connection string:</Text>
            <TextInput value={dbConnStr} onChange={(v) => setDbConnStr(sanitizePastedText(v))} />
          </Box>
          <Box marginTop={1}>
            <Text color="green">Press S to start</Text>
            <Text dimColor>  |  ESC to cancel</Text>
          </Box>
        </Box>
      )}

      {step === 'confirm' && (
        <Box flexDirection="column" marginTop={1}>
          <Text bold>Configuration Summary</Text>
          <Box marginTop={1} flexDirection="column">
            <Text>Mode: <Text bold>{mode}</Text></Text>
            {mode === 'distributed' && (
              <>
                <Text>Nodes: <Text bold>{nodeCount}</Text></Text>
                <Text>Base Port: <Text bold>{basePort}</Text></Text>
              </>
            )}
            <Text>Database: <Text bold>{dbConnStr || 'N/A'}</Text></Text>
          </Box>
          <Box marginTop={1}>
            <Text color="green">Press S to confirm and start</Text>
            <Text dimColor>  |  ESC to cancel</Text>
          </Box>
        </Box>
      )}

      {step === 'starting' && (
        <Box flexDirection="column" marginTop={1}>
          <Text color="yellow"><Spinner type="dots" /> Starting engines...</Text>
          <Text dimColor>This may take a few seconds</Text>
        </Box>
      )}

      {error && (
        <Box marginTop={1}>
          <Text color="red">Error: {error}</Text>
        </Box>
      )}
    </Box>
  );
};
