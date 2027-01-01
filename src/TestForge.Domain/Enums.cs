namespace TestForge.Domain;

public enum TestStatus { NotRun, Passed, Failed, Skipped, TimedOut, Cancelled, InfrastructureError }
public enum TestCategory { Unit, Component, Service, Integration, Api, E2E }
public enum RunState { Queued, Running, Completed, Cancelled, Faulted }
public enum RunMode { All, Category, Failed, Selected, Regression }
public enum GateStatus { NotEvaluated, Passed, Warning, Failed }
