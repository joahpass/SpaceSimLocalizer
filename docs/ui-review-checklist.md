# Build 24640309 界面审校说明

机器可读的正式记录位于 `docs/ui-review.json`。本页仅保留人工巡检摘要；
只有 JSON 中带截图、来源、引用点、字体结果且状态为 `passed` 的项目才计入实机审校率。

- [ ] 文件、编辑、视图、工具、脚本、关于
- [ ] 设置、相机、模拟顶栏
- [ ] 对象列表、未选择对象、父对象、位置、速度、旋转
- [ ] 材质、密度、质量、相态、温度、压力、表面积和颜色
- [ ] 粒子数量、求解器参数、稳定阶段、锁定速度和旋转
- [ ] 截图、导入、导出、上传到、偏好设置
- [ ] 历史回放、记录、时间轴和相机路径
- [ ] 教程、预设说明、Lua 文本面板和 Steam Workshop
- [ ] 搜索框提示、空状态、最小值和最大值
- [ ] 所有中文均无 `?` 替代字符或缺字方框

每项需记录截图、源字符串、源 RVA、实际 UI 引用点和审校人。内部日志、协议文本、
解析器标识符及第三方库错误不在汉化范围内。

## 求解器与历史页的处理方式

- `Solver parameters`：`exe-reference-scoped`，截图确认的两个显示引用均需重定向。
- `N-Body / Leapfrog / Quantile average`：`runtime-display-alias`。
- `Minimal / Cubic / Never / Remove intermediate`：`runtime-display-alias`；对应
  `.sim` 字段是持久化枚举值，禁止直接改成中文。
- `CPU / GPU`：行业缩写，保持原文。
