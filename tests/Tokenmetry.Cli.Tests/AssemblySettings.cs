// 进程级环境（HOME / XDG / 设备注册表路径）会被多个 CLI 用例改写，禁并行避免互踩。
[assembly: CollectionBehavior(DisableTestParallelization = true)]
