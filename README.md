# 归档内容检测 / Archive Inspector

面向视频制作项目的 Windows 归档检查工具。检查需求、素材、工程与成品是否齐全，区分内容缺失、无法读取与非标准目录。

支持批量导入文件夹和快捷方式、修正快捷方式目标、缺项白名单与 CSV 导出。扫描不会移动或删除素材；修改快捷方式目标会写回选定的 .lnk。

## 使用

自行构建后运行 dist/归档内容检测.exe。完整操作与目录判定规则见 [使用说明](使用说明.md)。当前目录规则面向中文视频项目归档，尚未提供可视化模板编辑。

## 构建与测试

需要 Windows、.NET Framework 4.x 编译器。源码没有第三方运行依赖。

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\tests\run.ps1
```

构建结果位于 dist。测试使用临时目录中的合成归档，不访问真实工作素材。

## 许可

当前公开源码供查看，尚未附带开源许可证。复用、修改或再分发前请取得权利人许可。
