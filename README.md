# Yuzi · Dalamud 插件库

当前发布 **NewFolder3 0.7.55.2518**，基于官方 .25，附对应源码、扩展壳与校验文件。

卫月第三方库链保持：

```text
https://raw.githubusercontent.com/yuanzil1243-oss/DalamudPlugins/main/pluginmaster.json
```

## 妖宫 50 层

优化追踪与击退重叠时的路线，提前回石头重置流沙。内置黑魔在流沙状态下优先使用瞬发。六组机制起始状态已通过离线检查，实战待验证。

## 组队协作（测试）

支持 2–4 人同版组队，建议 4 名远程 DPS，未适配正攻。队员默认自动响应，可在「組隊（測試）」页关闭。多人无人干预全流程尚未实机验证。请先阅读[组队验收步骤](NewFolder3/docs/组队模式验收.md)。

## 进本和循环

四宫支持自动传送进本。在副本外点击「启动 FSD」或「继续」，会前往所选地宫的入口并自动交互。 跨区传送可能消耗金币或传送券。若游戏弹出传送券确认，请手动选择。自动寻路需要 vnavmesh。

内置地宫循环（实验）支持以下职业。机工士四宫可用，黑魔法师仅支持妖宫和 U 宫。

默认关闭。先在 FSD 选择地宫，再到「说明」页的「自动输出」选择「内置地宫循环（实验）」。启用前请关闭外部循环和自动选敌。

- [使用说明](docs/使用说明.md) · [发布说明](docs/发布说明-0.7.55.2518.md)
- [安装包](dist/NewFolder3/0.7.55.2518/NewFolder3.zip) · [完整源码包](dist/NewFolder3/0.7.55.2518/NewFolder3-source.zip) · [扩展壳包](dist/NewFolder3/0.7.55.2518/NewFolder3-overlay.zip)
- [源码目录](NewFolder3/) · [开发说明](docs/开发说明.md) · [构建校验](dist/NewFolder3/0.7.55.2518/BUILDINFO.json) · [第三方声明](docs/第三方声明.md)

作者 John Smith / Yuzi；[原作者仓库](https://github.com/transparent-duck/NewFolder3)。独立的 NewFolder3ULab 不进入本库链。

## 测试通道

NewFolder3 测试通道暂时关闭。已安装 0.7.2511.02 或 0.7.2509.12 等高版本号测试包的用户，如未自动切回，请在副本外停止任务，备份并保留配置，关闭测试版选项后重新安装正式版。

## 历史版本

旧 .83-final-local 的857个原文件保留于[历史隔离区](archive/README.md)，不参与当前安装和更新。旧dist版本保留。活动源码随官方.24同步移除废弃模块和旧依赖，安装包仅包含本版所需文件。

版本规则：官方.24首改为.2401，后续为.2402；官方.25首改为.2501。
