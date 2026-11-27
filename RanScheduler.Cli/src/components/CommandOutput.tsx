import React from 'react';
import { Box, Text } from 'ink';

interface CommandOutputProps {
  title: string;
  children: React.ReactNode;
  footer?: string;
  status?: 'success' | 'error' | 'warning' | 'info';
}

const statusColors = {
  success: 'green',
  error: 'red',
  warning: 'yellow',
  info: 'cyan',
};

const statusIcons = {
  success: '✓',
  error: '✗',
  warning: '⚠',
  info: 'ℹ',
};

export const CommandOutput: React.FC<CommandOutputProps> = ({
  title,
  children,
  footer,
  status = 'info',
}) => {
  const color = statusColors[status];
  const icon = statusIcons[status];

  return (
    <Box flexDirection="column" padding={1}>
      <Box borderStyle="round" borderColor={color} padding={1} flexDirection="column">
        <Box marginBottom={1}>
          <Text bold color={color}>
            {icon} {title}
          </Text>
        </Box>
        {children}
        {footer && (
          <Box marginTop={1}>
            <Text dimColor>{footer}</Text>
          </Box>
        )}
      </Box>
    </Box>
  );
};
