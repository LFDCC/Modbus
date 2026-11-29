using Xunit;

// 这些测试共用本机端口空间与套接字资源，必须串行运行，避免端口竞争导致的假失败。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
