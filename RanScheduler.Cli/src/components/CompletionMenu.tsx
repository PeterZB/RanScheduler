import React from 'react';
import { Box, Text } from 'ink';
import { CompletionSuggestion } from '../services/TabCompletion';

interface CompletionMenuProps {
  suggestions: CompletionSuggestion[];
  selectedIndex: number;
}

export const CompletionMenu: React.FC<CompletionMenuProps> = ({ suggestions, selectedIndex }) => {
  if (suggestions.length === 0) {
    return null;
  }

  const displayCount = Math.min(suggestions.length, 8);
  const visible = suggestions.slice(0, displayCount);

  return (
    <Box flexDirection="column" marginTop={0}>
      <Box flexDirection="column" borderStyle="single" borderColor="gray" paddingX={1}>
        {visible.map((s, i) => (
          <Box key={s.value}>
            <Text
              color={i === selectedIndex ? 'black' : 'white'}
              backgroundColor={i === selectedIndex ? 'cyan' : undefined}
            >
              {i === selectedIndex ? '> ' : '  '}
              {s.label.padEnd(12)}
            </Text>
            {s.description && (
              <Text dimColor> {s.description}</Text>
            )}
          </Box>
        ))}
        {suggestions.length > displayCount && (
          <Text dimColor>  ... and {suggestions.length - displayCount} more</Text>
        )}
      </Box>
    </Box>
  );
};
