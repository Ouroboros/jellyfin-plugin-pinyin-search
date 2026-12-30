# Jellyfin Pinyin & Japanese Romaji Search Plugin

原生 Jellyfin 12.4+（`.NET 10.0`）**中文拼音（首字母/全拼）+ 日文平/片假名及日文汉字罗马字（Romaji）**搜索插件。

基于 Jellyfin 12 原生 `IInternalSearchProvider` 接口实现，**无需修改任何影片标题、`ForcedSortName` 或 `.nfo` 文件**，搜索结果自动与 Jellyfin 内置 `SqlSearchProvider` 按最高分融合排序。

## 特性

- **原生 `IInternalSearchProvider` 融合**：与内置 SQL 搜索并行执行并按最高分合并，不影响任何中/日/英文原生搜索。
- **中文首字母 + 全拼 + 副标题匹配**：支持 `fkysr`（疯狂原始人）、`sdsxs`（圣斗士星矢）、`cjjc`（警察故事3：超级警察）、`lvpishu` / `lupishu` / `lüpishu`（绿皮书）等；内置简繁体影视多音字短语表与双读音兼容。
- **日文汉字（Kanji）+ 平/片假名 + 半角片假名罗马字搜索**：
  - 集成纯托管 C# 形态素分析器 **LibNMeCab + IPAdic**（零原生 C++ `.so`/`.dll` 依赖，Linux x64/ARM64/Windows 通用；内存映射文件，GC 堆增量 < 1 MB），并内置常见动画/影视当て字读音补充表。
  - 同时索引 `Name` 和 `OriginalTitle`：例如 `boku` → 我的英雄学院（`僕のヒーローアカデミア`）/ 未闻花名（`僕達`）、`kimetsu` / `yaiba` → 鬼灭之刃（`鬼滅の刃`）、`kiminonawa` / `kiminonaha` → 你的名字（`君の名は。`）、`seiya` / `seinto` → 圣斗士星矢（`聖闘士星矢`）、`jujutsu` / `kaisen` → 咒术回战（`呪術廻戦`）、`ajin` → 亚人（`亜人`）、`guranburu` → 碧蓝之海、`obarodo` → OVERLORD、`shana` → 灼眼的夏娜、`hauru` → 哈尔的移动城堡。
  - 兼容赫本式与训令式/输入法拼写（`shi`/`si`、`chi`/`ti`、`tsu`/`tu`、`fu`/`hu`、`bocchi`/`botchi`/`botti`）、长音 `ー` 简写与双写（`doragonboru` / `doragonbooru`）、`Reading` + `Pronounciation` 双读音、外来语组合假名、半角片假名及长音符查询（`Tōkyō` / `Rurūshu`）。
- **符号与 Unicode 规范化**：支持全角字符（`Ｄ×Ｄ`、`Ｒｅ`）、罗马数字（`II`/`III`/`IV`/`Ⅰ-Ⅹ`）、`× -> x`、`ü -> v/u`（仅限中文音节，不破坏 `EVA`/`OVA`）及 NFD/NFC 变音符。
- **完整权限与去重**：调用原生 `BaseItem.IsVisibleStandalone(user)`，严格遵守 `BlockedTags`（如 `_hide`）、`AllowedTags`、家长分级、库级目录权限，自动排除虚拟条目及合并版本的副版本（`PrimaryVersionId`）。
- **无锁并发索引**：启动后延迟预热内存索引，监听 `ILibraryManager` 增删改事件实时更新，配置变更时原子切换字典无空窗。

## 环境要求

- **Jellyfin 12.4.0+**（`.NET 10.0` 运行时）

## 安装与更新

### 方式一：通过 Jellyfin 插件仓库一键安装/更新（推荐）

1. 打开 Jellyfin 管理后台 → **插件（Plugins）** → **存储库（Repositories）** → 添加：
   - 名称：`Pinyin Search`
   - URL：
     ```text
     https://raw.githubusercontent.com/Ouroboros/jellyfin-plugin-pinyin-search/main/manifest.json
     ```
2. 切到 **目录（Catalog）**，找到 **Pinyin Search** 安装或更新到最新版本（`1.2.0.0`）。
3. 重启 Jellyfin 容器/服务即可生效。

### 方式二：手动安装

1. 从 [Releases](https://github.com/Ouroboros/jellyfin-plugin-pinyin-search/releases) 下载对应版本的 `pinyin-search_<version>.zip`。
2. 完整解压到 Jellyfin 插件目录：`<config>/plugins/PinyinSearch_<version>/`（保留 `IpaDic/` 子目录）。
3. 重启 Jellyfin 即可生效。

## 从源码编译

需要 `.NET 10.0 SDK`：

```bash
dotnet build Jellyfin.Plugin.PinyinSearch/Jellyfin.Plugin.PinyinSearch.csproj -c Release
```

## 依赖与许可

- 中文拼音：[ToolGood.Words.Pinyin](https://github.com/toolgood/ToolGood.Words)
- 日文形态素分词：[LibNMeCab](https://github.com/komutan/NMeCab) + IPAdic
- License: [MIT](LICENSE)
