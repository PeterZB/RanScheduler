import React from 'react';
import { Box, Text } from 'ink';

interface LayoutProps {
  children: React.ReactNode;
  title?: string;
  footer?: string;
  activePanel?: string;
}

export const Layout: React.FC<LayoutProps> = ({ children, title, footer, activePanel }) => {
  return (
    <Box flexDirection="column" height={process.stdout.rows || 24}>
      {/* Header */}
      <Box height={3} borderStyle="round" borderColor="cyan" justifyContent="center" alignItems="center">
        <Text bold color="cyan">
          {title || 'RanScheduler'}
        </Text>
        <Text dimColor>  v1.0</Text>
      </Box>

      {/* Main Content */}
      <Box flexDirection="row" flexGrow={1}>
        {children}
      </Box>

      {/* Footer */}
      {footer && (
        <Box height={3} borderStyle="single" paddingX={1} justifyContent="space-between">
          <Text dimColor>{footer}</Text>
          {activePanel && (
            <Text dimColor>Panel: {activePanel}</Text>
          )}
        </Box>
      )}
    </Box>
  );
};
