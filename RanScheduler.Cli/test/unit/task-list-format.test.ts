import { test } from 'node:test';
import assert from 'node:assert/strict';
import { formatTaskList, TaskListJob } from '../../src/services/taskListFormat';

const jobs: TaskListJob[] = [
  {
    id: '179602395457459',
    type: 'PythonScript',
    name: 'hello-python-with-a-very-long-name',
    status: 'Active',
    nextTrigger: '2026-11-30T15:47:30+08:00',
    retry: 0,
  },
  {
    id: '179602496972363',
    type: 'Go',
    name: 'go-job',
    status: 'Paused',
    nextTrigger: '2026-11-30T16:00:00+08:00',
    retry: 2,
  },
];

test('task list uses a wide table without gluing type and name', () => {
  const text = formatTaskList(jobs, 120);
  assert.match(text, /ID\s+Type\s+Name\s+Status\s+Next trigger\s+Retry/);
  assert.ok(!text.includes('PythonScripthello'), text);
  assert.match(text, /PythonScript\s+hello-python/);
  assert.match(text, /Paused/);
  assert.match(text, /179602395457459/);
});

test('task list falls back to a card layout on an 80-column terminal', () => {
  const text = formatTaskList(jobs, 80);
  assert.ok(!text.includes('PythonScripthello'), text);
  assert.match(text, /179602395457459\s+PythonScript\s+\[Active\]/);
  assert.match(text, /Name:\s+hello-python-with-a-very-long-name/);
  assert.match(text, /Next:\s+\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}/);
  assert.match(text, /Retry: 2/);
});
