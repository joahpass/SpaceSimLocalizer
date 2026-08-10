# Steam 创意工坊发布记录

SpaceSim 当前把订阅内容作为对象或模拟加载，因此创意工坊项目只作为汉化入口，
实际工具由 GitHub Releases 提供。

已发布项目：

- 标题：`SpaceSim Localizer | 简中・日本語・Français`
- Workshop ID：`3781167033`
- 页面：https://steamcommunity.com/sharedfiles/filedetails/?id=3781167033
- 可见性：公开
- 兼容版本：Steam App `4055380`、Build `24640309`
- 内容：无游戏资源的空白 `.sim` 入口、双语说明及小于 1 MB 的预览图

`metadata.json` 是提交元数据，`published-item.json` 保存公开项目 ID 和提交状态。
维护者可使用 `tools/SpaceSimWorkshopUploader` 复用同一项目更新内容，避免重复创建。
订阅该项目本身不会修改游戏；不要上传 EXE、API 密钥、Steam 凭据或游戏资源。
