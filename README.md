# Jellyfin Pinyin Search Plugin

原生 Jellyfin 12.4+（`.NET 10.0`）中文拼音首字母与全拼搜索插件。

基于 Jellyfin 12 原生 `IInternalSearchProvider` 接口实现，**无需修改任何影片标题、`ForcedSortName` 或 `.nfo` 文件**，搜索结果自动与 Jellyfin 内置 `SqlSearchProvider` 按最高分融合排序。

## 特性

- **原生 `IInternalSearchProvider` 融合**：与内置 SQL 搜索并行执行并按最高分合并，不影响任何中英文原生搜索。
- **首字母 + 全拼 + 副标题匹配**：支持 `fkysr`（疯狂原始人）、`sdsxs`（圣斗士星矢）、`cjjc`（警察故事3：超级警察）、`lvpishu` / `lupishu` / `lüpishu`（绿皮书）等。
- **简繁体 & 影视多音字优化**：内置常见电影/剧集/动画多音字短语表（支持简体与繁体），以及 `哪吒`（nezha/nazha）、`咖喱`（gali/kali）、`我是谁`（shei/shui）等双读音兼容。
- **符号与 Unicode 规范化**：支持全角字符（`Ｄ×Ｄ`、`Ｒｅ`）、罗马数字（`II`/`III`/`IV`/`Ⅰ-Ⅹ`）、`× -> x`、`ü -> v/u`（仅限中文音节，不破坏 `EVA`/`OVA` 等英文词）以及 NFD/NFC 变音符。
- **完整权限与去重**：调用原生 `BaseItem.IsVisibleStandalone(user)`，严格遵守 `BlockedTags`（如 `_hide`）、`AllowedTags`、家长分级、库级目录权限，自动排除虚拟条目及合并版本的副版本（`PrimaryVersionId`）。
- **无锁并发索引**：启动后延迟预热内存索引，监听 `ILibraryManager` 增删改事件实时更新，配置变更时原子切换字典无空窗。

## 环境要求

- **Jellyfin 12.4.0+**（`.NET 10.0` 运行时）

## 安装方式

### 方式一：通过 Jellyfin 插件仓库一键安装（推荐）

1. 打开 Jellyfin 管理后台 → **插件（Plugins）** → **存储库（Repositories）** → 添加：
   - 名称：`Pinyin Search`
   - URL：
     ```text
     https://raw.githubusercontent.com/Ouroboros/jellyfin-plugin-pinyin-search/main/manifest.json
     ```
2. 切到 **目录（Catalog）**，找到 **Pinyin Search** 点击安装。
3. 重启 Jellyfin 容器/服务即可生效。

### 方式二：手动安装

1. 从 [Releases](https://github.com/Ouroboros/jellyfin-plugin-pinyin-search/releases) 下载 `pinyin-search_1.0.0.0.zip`。
2. 解压到 Jellyfin 插件目录：`<config>/plugins/PinyinSearch_1.0.0.0/`（确保 `Jellyfin.Plugin.PinyinSearch.dll`、`ToolGood.Words.Pinyin.dll`、`meta.json` 直接位于该目录下）。
3. 重启 Jellyfin 即可生效。

## 从源码编译

需要 `.NET 10.0 SDK`：

```bash
dotnet build Jellyfin.Plugin.PinyinSearch/Jellyfin.Plugin.PinyinSearch.csproj -c Release
```

## 依赖与许可

- 拼音词库：[ToolGood.Words.Pinyin](https://github.com/toolgood/ToolGood.Words)
- License: [MIT](LICENSE)
