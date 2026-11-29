export interface CompletionSuggestion {
  label: string;
  value: string;
  description?: string;
}

const COMMANDS: CompletionSuggestion[] = [
  { label: 'start', value: 'start', description: 'Start engine (FILE, or --config FILE)' },
  { label: 'stop', value: 'stop', description: 'Stop nodes (--all, --force)' },
  { label: 'restart', value: 'restart', description: 'Restart node (--config)' },
  { label: 'status', value: 'status', description: 'Show cluster status' },
  { label: 'monitor', value: 'monitor', description: 'Open real-time dashboard' },
  { label: 'logs', value: 'logs', description: 'Tail logs (--node)' },
  { label: 'trigger', value: 'trigger', description: 'Trigger job (--job, --node)' },
  { label: 'clear', value: 'clear', description: 'Clear screen' },
  { label: 'exit', value: 'exit', description: 'Exit CLI' },
  { label: 'help', value: 'help', description: 'Show help' },
];

const FLAGS: Record<string, CompletionSuggestion[]> = {
  start: [
    { label: '--config', value: '--config', description: 'Config file path' },
    { label: '-c', value: '-c', description: 'Config file path' },
  ],
  stop: [
    { label: '--all', value: '--all', description: 'Stop all nodes' },
    { label: '--force', value: '--force', description: 'Force kill' },
  ],
  restart: [
    { label: '--config', value: '--config', description: 'Config file path' },
    { label: '-c', value: '-c', description: 'Config file path' },
  ],
  logs: [
    { label: '--all', value: '--all', description: 'All nodes (prefix each line with [node-id])' },
    { label: '-a', value: '-a', description: 'All nodes' },
    { label: '--node', value: '--node', description: 'Node ID' },
    { label: '-n', value: '-n', description: 'Node ID' },
    { label: '--type', value: '--type', description: 'Log type: system | job | all' },
    { label: '-t', value: '-t', description: 'Log type: system | job | all' },
  ],
  trigger: [
    { label: '--job', value: '--job', description: 'Job ID' },
    { label: '-j', value: '-j', description: 'Job ID' },
    { label: '--node', value: '--node', description: 'Node ID' },
    { label: '-n', value: '-n', description: 'Node ID' },
  ],
};

export function getCompletions(input: string): CompletionSuggestion[] {
  const trimmed = input.trimStart();
  if (!trimmed) {
    return COMMANDS;
  }

  const tokens = trimmed.split(/\s+/);
  const lastToken = tokens[tokens.length - 1];
  const command = tokens[0];

  // Complete command name
  if (tokens.length === 1) {
    return COMMANDS.filter((c) => c.value.startsWith(lastToken.toLowerCase()));
  }

  // Complete flag
  if (lastToken.startsWith('-')) {
    const flags = FLAGS[command] || [];
    return flags.filter((f) => f.value.startsWith(lastToken.toLowerCase()));
  }

  // Suggest flags for current command
  const flags = FLAGS[command] || [];
  return flags;
}
