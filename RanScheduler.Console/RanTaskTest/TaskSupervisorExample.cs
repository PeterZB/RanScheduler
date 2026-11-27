using RanScheduler.Core.RanTask;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Tasks;

namespace RanScheduler.Test.RanTaskTest
{
    public class TaskSupervisorExample
    {
        CancellationTokenSource _tokenSource = new CancellationTokenSource();
        public void RunLoopExample() 
        {
            // 创建监管策略
            var policy = new SupervisionPolicy
            {
                MaxConcurrency = 10,
                DefaultTimeout = TimeSpan.FromSeconds(30),
                EnableDeadlockDetection = true,
                DeadlockThreshold = TimeSpan.FromMinutes(2),
                DefaultRetryPolicy = new RetryPolicy
                {
                    MaxRetryCount = 3,
                    RetryInterval = TimeSpan.FromSeconds(1),
                    UseExponentialBackoff = true
                }
            };
            using var supervisor = new TaskSupervisor(policy);

            supervisor.SubmitLoopTask(LoopRun, "SystemLoopExample");

            
            //Task.Factory.StartNew(LoopRun, _tokenSource.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        public static async Task RunExample()
        {
            // 创建监管策略
            var policy = new SupervisionPolicy
            {
                MaxConcurrency = 10,
                DefaultTimeout = TimeSpan.FromSeconds(30),
                EnableDeadlockDetection = true,
                DeadlockThreshold = TimeSpan.FromMinutes(2),
                DefaultRetryPolicy = new RetryPolicy
                {
                    MaxRetryCount = 3,
                    RetryInterval = TimeSpan.FromSeconds(1),
                    UseExponentialBackoff = true
                }
            };

            // 创建监管器
            using var supervisor = new TaskSupervisor(policy);
            //    // 示例1: 正常任务执行
            //    var result1 = await supervisor.SubmitAsync(async (ct) =>
            //    {
            //        await Task.Delay(1000, ct);
            //        Console.WriteLine("Task 1 completed successfully");
            //    }, "ExampleTask1");

            //    Console.WriteLine($"Task 1 result: {result1.Success}, State: {result1.FinalState}");

            //    // 示例2: 会失败但会重试的任务
            //    var attemptCount = 0;
            //    var result2 = await supervisor.SubmitAsync(async (ct) =>
            //    {
            //        attemptCount++;
            //        if (attemptCount < 3)
            //        {
            //            throw new InvalidOperationException("Simulated failure");
            //        }
            //        await Task.Delay(500, ct);
            //        Console.WriteLine("Task 2 completed after retries");
            //    }, "ExampleTask2");

            //    Console.WriteLine($"Task 2 result: {result2.Success}, Attempts: {attemptCount}");

            //    try
            //    {
            //        // 示例3: 超时任务
            //        var result3 = await supervisor.SubmitAsync(async (ct) =>
            //        {
            //            await Task.Delay(5000, ct); // 这个会超时
            //        }, "ExampleTask3", TimeSpan.FromSeconds(1));

            //        Console.WriteLine($"Task 3 result: {result3.Success}, State: {result3.FinalState}");
            //    }
            //    catch (TaskCanceledException ex)
            //    {
            //        Console.WriteLine(ex.ToString());
            //    }


            //    // 示例4: 批量提交任务
            //    var tasks = new List<Task>();
            //    for (int i = 0; i < 20; i++)
            //    {
            //        var taskId = i;
            //        tasks.Add(Task.Run(async () =>
            //        {
            //            var result = await supervisor.SubmitAsync(async (ct) =>
            //            {
            //                await Task.Delay(100, ct);
            //                Console.WriteLine($"Batch task {taskId} completed");
            //            }, $"BatchTask-{taskId}");
            //        }));
            //    }
            //    // 示例5: 系统循环线程

            //    await Task.WhenAll(tasks);

            //    // 获取性能指标
            //    var metrics = supervisor.GetMetrics();
            //    Console.WriteLine($"\nPerformance Metrics:");
            //    Console.WriteLine($"Total Tasks: {metrics.TotalTasks}");
            //    Console.WriteLine($"Success Rate: {metrics.SuccessRate:P2}");
            //    Console.WriteLine($"Average Execution Time: {metrics.AverageExecutionTimeMs}ms");
            //    Console.WriteLine($"Current Concurrency: {metrics.CurrentConcurrency}/{policy.MaxConcurrency}");
            //}

            //public static async Task RunAdvancedExample()
            //{
            //    using var supervisor = new TaskSupervisor();

            //    // 自定义重试策略
            //    var customRetryPolicy = new RetryPolicy
            //    {
            //        MaxRetryCount = 5,
            //        UseExponentialBackoff = true,
            //        ShouldRetry = ex => ex is not ArgumentNullException // 除了参数空异常外都重试
            //    };

            //    // 提交带复杂逻辑的任务
            //    var result = await supervisor.SubmitAsync<int>(async (ct) =>
            //    {
            //        // 模拟一些工作
            //        for (int i = 0; i < 10; i++)
            //        {
            //            ct.ThrowIfCancellationRequested();
            //            await Task.Delay(100, ct);
            //        }
            //        return 42; // 返回结果
            //    }, "ComplexTask", TimeSpan.FromMinutes(1), customRetryPolicy);

            //    if (result.Success)
            //    {
            //        Console.WriteLine($"Task completed with result: {result.Result}");
            //    }
            //    else
            //    {
            //        Console.WriteLine($"Task failed: {result.Exception?.Message}");
            //    }
        }
        public void LoopRun()
        {
            while (true)
            {
                //if (_tokenSource.Token.IsCancellationRequested)
                //{
                    
                //    break;
                //}
                Thread.Sleep(1000);
                Console.WriteLine("Inner loop task running...");
            }
        }
    }
}
