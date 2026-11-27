import React from 'react';
import { Box, Text } from 'ink';

export const Logo: React.FC<{ small?: boolean }> = ({ small }) => {
  if (small) {
    return (
      <Box flexDirection="column">
        <Text bold color="cyan"> _____              _____      _              _       _           </Text>
        <Text bold color="cyan">|  __ \            / ____|    | |            | |     | |          </Text>
        <Text bold color="cyan">| |__) |__ _ _ __ | (___   ___| |__   ___  __| |_   _| | ___ _ __ </Text>
        <Text bold color="cyan">|  _  // _` | '_ \ \___ \ / __| '_ \ / _ \/ _` | | | | |/ _ \ '__|</Text>
        <Text bold color="cyan">| | \ \ (_| | | | |____) | (__| | | |  __/ (_| | |_| | |  __/ |   </Text>
        <Text bold color="cyan">|_|  \_\__,_|_| |_|_____/ \___|_| |_|\___|\__,_|\__,_|_|\___|_|   </Text>
      </Box>
    );
  }
  return (
    <Box flexDirection="column" marginBottom={1}>
      <Text bold color="cyan"> _____              _____      _              _       _           </Text>
      <Text bold color="cyan">|  __ \            / ____|    | |            | |     | |          </Text>
      <Text bold color="cyan">| |__) |__ _ _ __ | (___   ___| |__   ___  __| |_   _| | ___ _ __ </Text>
      <Text bold color="cyan">|  _  // _` | '_ \ \___ \ / __| '_ \ / _ \/ _` | | | | |/ _ \ '__|</Text>
      <Text bold color="cyan">| | \ \ (_| | | | |____) | (__| | | |  __/ (_| | |_| | |  __/ |   </Text>
      <Text bold color="cyan">|_|  \_\__,_|_| |_|_____/ \___|_| |_|\___|\__,_|\__,_|_|\___|_|   </Text>
      <Text dimColor>           Distributed Job Scheduler</Text>
    </Box>
  );
};
