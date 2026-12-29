# SoundFactory 联动维护规则

- 以 CYEK-Protocol 的 PROTOCOL.md、schemas/wave.schema.json、schemas/bridge.schema.json 为准。程序版本来自 Updates.Tag，协议单独版本化。1.x 仅新增可选字段。
- CF_HDROP 的 WAV 必须独立可用。保留项目、固定目录和 REAPER 三种模式。CYEK.Factory.Wave.v1 仅描述这次交付的渲染结果，禁止附带原音效库路径、全局会话、配置、原始数据库或私人信息。
- 不支持的能力不发布；断连和主版本不兼容时保留文件拖放。不可在实时音频线程等待 IPC 或读写磁盘。新 Take 不覆盖旧版。
- 变更后运行 tests/Checks.csproj 的 --bridge 检查与协议兼容测试，确认导出的真实 WAV 与元数据一致。区分 Debug、Release 和 dist，测试版不要覆盖日用版或直接对外发布。
