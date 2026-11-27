-- RanScheduler Test Jobs Setup (Single INSERT Statement)
-- Execute in MySQL

INSERT INTO RanTimeJob (
    JobId, JobName, JobCron, JobRunType, JobRetry, JobSourceType, JobStatus, 
    JobAddress, JobFuncName, JobData, JobVersion, AllowedNodes, 
    NextTriggerTime, NextReadableTriggerTime, JobTriggerStatus, LastTriggerTime, JobGroup, 
    AddTime, UpdateTime, UpdatedAt
) VALUES 
    (2001, 'DllHelloWorld', '0/10 * * * * ?', 1, 3, 1, 0, 'RanScheduler.TestJobs', 'RanScheduler.TestJobs.Jobs.HelloWorldJob::ExecuteJob', '{"Description":"Hello World"}', 1, NULL, UNIX_TIMESTAMP() * 1000 + 10000, DATE_FORMAT(DATE_ADD(NOW(), INTERVAL 10 SECOND), '%Y-%m-%d %H:%i:%s'), 0, 0, 'Test', NOW(), NOW(), NOW()),
    (2002, 'DllCpuIntensive', '0 0 * * * ?', 1, 3, 1, 0, 'RanScheduler.TestJobs', 'RanScheduler.TestJobs.Jobs.CpuIntensiveJob::ExecuteJob', '{"Description":"CPU Fibonacci"}', 1, NULL, UNIX_TIMESTAMP() * 1000 + 3600000, DATE_FORMAT(DATE_ADD(NOW(), INTERVAL 1 HOUR), '%Y-%m-%d %H:%i:%s'), 0, 0, 'Test', NOW(), NOW(), NOW()),
    (2003, 'DllDataProcessing', '0 0/5 * * * ?', 1, 3, 1, 0, 'RanScheduler.TestJobs', 'RanScheduler.TestJobs.Jobs.DataProcessingJob::ExecuteJob', '{"Description":"Data Processing"}', 1, NULL, UNIX_TIMESTAMP() * 1000 + 300000, DATE_FORMAT(DATE_ADD(NOW(), INTERVAL 5 MINUTE), '%Y-%m-%d %H:%i:%s'), 0, 0, 'Test', NOW(), NOW(), NOW()),
    (2004, 'DllRandomFail', '0/30 * * * * ?', 1, 5, 1, 0, 'RanScheduler.TestJobs', 'RanScheduler.TestJobs.Jobs.RandomFailJob::ExecuteJob', '{"Description":"Random Fail Test"}', 1, NULL, UNIX_TIMESTAMP() * 1000 + 30000, DATE_FORMAT(DATE_ADD(NOW(), INTERVAL 30 SECOND), '%Y-%m-%d %H:%i:%s'), 0, 0, 'Test', NOW(), NOW(), NOW()),
    (2005, 'DllHttpCall', '0 0/1 * * * ?', 1, 3, 1, 0, 'RanScheduler.TestJobs', 'RanScheduler.TestJobs.Jobs.HttpCallJob::ExecuteJob', '{"Description":"HTTP Call"}', 1, NULL, UNIX_TIMESTAMP() * 1000 + 60000, DATE_FORMAT(DATE_ADD(NOW(), INTERVAL 1 MINUTE), '%Y-%m-%d %H:%i:%s'), 0, 0, 'Test', NOW(), NOW(), NOW()),
    (2006, 'DllParameterized', '0 0/2 * * * ?', 1, 3, 1, 0, 'RanScheduler.TestJobs', 'RanScheduler.TestJobs.Jobs.ParameterizedJob::ExecuteJob', '{"TargetDirectory":"C:\\\\Temp","FilePattern":"*.log"}', 1, NULL, UNIX_TIMESTAMP() * 1000 + 120000, DATE_FORMAT(DATE_ADD(NOW(), INTERVAL 2 MINUTE), '%Y-%m-%d %H:%i:%s'), 0, 0, 'Test', NOW(), NOW(), NOW())
ON DUPLICATE KEY UPDATE 
    JobName = VALUES(JobName), 
    JobCron = VALUES(JobCron), 
    JobAddress = VALUES(JobAddress), 
    JobFuncName = VALUES(JobFuncName), 
    UpdatedAt = NOW();

SELECT 'Test Jobs Created' as Result;
SELECT JobId, JobName, JobGroup, JobTriggerStatus, LastTriggerTime FROM RanTimeJob WHERE JobId BETWEEN 2001 AND 2006;
