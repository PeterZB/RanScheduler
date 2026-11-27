import React from 'react';
import { Box } from 'ink';

interface HistoryBlockProps {
  status: 'success' | 'error' | 'info' | 'pending';
  children: React.ReactNode;
}

const statusColors = {
  success: 'green',
  error: 'red',
  info: 'cyan',
  pending: 'yellow',
};

export const HistoryBlock: React.FC<HistoryBlockProps> = ({ status, children }) => {
  const color = statusColors[status];
  return (
    <Box borderStyle="round" borderColor={color} paddingX={1} marginY={0} flexDirection="column">
      {children}
    </Box>
  );
};
