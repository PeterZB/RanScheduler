package main

// RanScheduler Go 任务示例。
//
// 构建：
//   go build -o sample-job.exe .
//
// 添加任务：
//   rs task add --name go-hello --cron "0/30 * * * * ?" --type go \
//     --binary D:/code/Product/RanScheduler/examples/go/sample-job.exe
//
// 引擎调用：
//   sample-job.exe --request request.json --result result.json

import (
	"encoding/json"
	"flag"
	"fmt"
	"os"
)

type Request struct {
	JobID          int64           `json:"jobId"`
	JobName        string          `json:"jobName"`
	JobCron        string          `json:"jobCron"`
	FiringTime     int64           `json:"firingTime"`
	TimeoutSeconds int             `json:"timeoutSeconds"`
	Arguments      json.RawMessage `json:"arguments"`
}

type Result struct {
	Success bool        `json:"success"`
	Log     string      `json:"log"`
	Result  interface{} `json:"result"`
	Error   string      `json:"error"`
}

func main() {
	requestPath := flag.String("request", "", "request JSON path")
	resultPath := flag.String("result", "", "result JSON path")
	flag.Parse()

	if *requestPath == "" || *resultPath == "" {
		fmt.Fprintln(os.Stderr, "missing --request or --result")
		os.Exit(2)
	}

	raw, err := os.ReadFile(*requestPath)
	if err != nil {
		writeResult(*resultPath, Result{Success: false, Error: err.Error()})
		os.Exit(1)
	}

	var request Request
	if err := json.Unmarshal(raw, &request); err != nil {
		writeResult(*resultPath, Result{Success: false, Error: err.Error()})
		os.Exit(1)
	}

	fmt.Printf("[GoJob] job=%s id=%d arguments=%s\n",
		request.JobName, request.JobID, string(request.Arguments))

	writeResult(*resultPath, Result{
		Success: true,
		Log:     "hello from Go",
		Result: map[string]interface{}{
			"language": "go",
			"message":  "hello from Go",
		},
	})
}

func writeResult(path string, result Result) {
	data, err := json.MarshalIndent(result, "", "  ")
	if err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
	if err := os.WriteFile(path, data, 0o644); err != nil {
		fmt.Fprintln(os.Stderr, err)
		os.Exit(1)
	}
}
