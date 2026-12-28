# XQC ANYTHING

用鼠标侧键在 Windows 上听写中英文。把光标放进输入框，按一下后侧键，看到红点后开始说话。文字会随你说话陆续出现。再按一下后侧键，就能停下来检查和修改。

**[下载 Windows 源码包](https://github.com/YixiaJack/XQC-ANYTHING/archive/refs/heads/main.zip)**　·　[安装](#安装)　·　[自定义词表](#自定义词表)　·　[故障排查](#故障排查)

## 操作

| 操作 | 效果 |
| --- | --- |
| 后侧键 · XButton1 | 开始或结束听写，保留文字 |
| 前侧键 · XButton2 | 听写中先结束、等文字写完再按回车。空闲时直接回车 |
| 按住 Shift 再按侧键 | 临时使用鼠标原有的后退或前进功能 |
| 左击屏幕底部的计时条 | 结束听写，保留文字 |
| 右击计时条 | 取消剩余识别和回车，已输入的文字会保留 |
| 右击托盘图标 | 暂停映射、切换登录自启或退出 |

> [!IMPORTANT]
> 前侧键是全局回车。在聊天窗口可能发送消息，在终端可能执行命令。首次使用请先打开空白记事本，试试后侧键开始和停止。

单次听写最长 5 分钟。程序会检查前台窗口和可识别的输入控件。切走窗口会取消后续输入，已经写入的内容不会撤回。网页和自绘控件可能共用同一个窗口句柄，听写中请保持光标位置，输入敏感信息前请先暂停映射。

## 安装

准备一台 Windows 10 或 11 x64 电脑、带两个侧键的鼠标、麦克风，以及 [Python 3.11 x64](https://www.python.org/downloads/release/python-3119/)。安装 Python 时保留 Python Launcher。默认使用 CPU，无需显卡或 API 密钥。

1. 将 ZIP 完整解压到一个可写的固定目录。
2. 双击 `install.cmd`。脚本会在项目目录下创建独立的 Python 环境，调用 .NET Framework 4.x 自带的 C# 编译器，并从 Hugging Face 下载约 199 MB 的识别模型。下载后会核对 SHA-256。
3. 看到 `Checks passed` 后双击 **`XqcAnything.exe`**。程序常驻系统托盘，默认不开机自启。第一次按侧键若提示正在加载，请稍等片刻再按。
4. 以后直接打开 `XqcAnything.exe` 即可。保留整个目录，程序需要同目录下的脚本、运行环境和模型。

安装时需要访问 PyPI 和 Hugging Face。下载中断可重跑安装脚本，服务器支持断点续传时会从已下载的位置继续。更新前先从托盘退出。卸载时先关闭登录自启并退出，再删除解压目录。

## 自定义词表

复制 [`hotwords.example.txt`](hotwords.example.txt) 为同目录的 `hotwords.txt`，用 UTF-8 保存，重启程序生效。每行依次填写显示文本、正数权重和可选的读法。用下划线连接同一短语里的单词。

```text
语音识别 1.5
GitHub 2.0 GIT_HUB
VS_Code 1.5 V_S_CODE
```

比如识别出 `GIT HUB` 或 `GITHUB` 时，都会写成 `GitHub`。显示文本包含数字时要另写一个不含数字的读法。权重过高容易误识别，建议从 1.5 开始。删除个人词表会恢复示例，保留空文件可以关闭热词。不要编辑自动生成的 `model/hotwords.txt`。

## 麦克风与可选 GPU

- 默认使用 Windows 的默认录音设备。可在根目录创建 `microphone.txt`，只写一行设备名称中有辨识度的部分。下次听写时会重新查找。找不到指定设备时会停止录音，移除该文件即可恢复默认。
- 如需 NVIDIA 显卡辅助英文纠词，在项目目录的 PowerShell 运行 `.\install.cmd --gpu`。需要兼容 CUDA 12 的驱动，会另下载约 1.62 GB 的模型和 GPU 依赖。主识别仍在 CPU 上运行。
- 辅助模型只核对最近几秒里的英文候选词，纠词范围限于词表。第一个 GPU 空闲显存不足 5 GiB 或辅助进程退出时，CPU 听写仍可使用。创建空文件 `cpu-only.flag` 并重启即可停用辅助模型。

## 数据与隐私

安装完成后，语音识别在本机运行。按下后侧键开始听写时才打开麦克风。程序不保存录音和听写历史，使用 Windows `SendInput` 输入文字，不经过剪贴板。文字进入目标应用后由该应用处理。

`last-state.txt` 只覆盖记录最近一次运行状态、时间、音量和计数等诊断信息。个人词表、设备偏好、诊断文件、模型、运行环境和音频均由 [`.gitignore`](.gitignore) 排除。

## 故障排查

| 现象 | 检查方式 |
| --- | --- |
| 找不到 Python | 运行 `py -3.11 --version`。确认已安装 64 位 Python 3.11 和 Launcher |
| 按侧键仍会前进或后退 | 在鼠标驱动中将侧键恢复为标准后退和前进，检查托盘是否已暂停映射 |
| 没有红点或听不到声音 | 检查 Windows 麦克风权限、默认录音设备和静音开关。查看设备列表可运行 `.\runtime\Scripts\python.exe -m sounddevice` |
| 有文字却没有写入 | 先在普通权限的记事本试用。管理员窗口、密码框及部分自绘控件可能无法接收模拟输入 |
| 提示已有程序运行 | 从托盘退出已运行的语音侧键程序。单实例保护会阻止两个版本同时接管侧键 |
| 识别服务退出 | 在 PowerShell 运行 `.\install.cmd --check`。词表格式错误会显示行号，缺少依赖或模型可重跑 `.\install.cmd` |

## 验证与源码

在仓库根目录运行。以下检查不打开麦克风，也不会向当前窗口发送按键。

```powershell
# 只使用已安装的本地文件，检查按键映射、浮窗、静音识别和进程通信
.\install.cmd --check

# 安装并用上游的两段公开样音测试流式识别
.\install.cmd --samples

# 使用已经下载的样音再次离线检查
.\install.cmd --check --samples

# 只需 Python 标准库的单元测试
py -3.11 -m unittest discover -s tests -v
```

[`XqcAnything.cs`](XqcAnything.cs) 处理鼠标映射、托盘、浮窗和文字输入。[`stream.py`](stream.py) 负责音频采集和流式识别。[`vocabulary.py`](vocabulary.py) 合并英文片段，只提交稳定的文字。[`turbo.py`](turbo.py) 是可选的 GPU 辅助进程。

主识别使用 [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) 和 [中英双语 Zipformer](https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/tree/98590b7ed6443e77b714204da2757d75e1a642f4)。可选模块使用 [faster-whisper](https://github.com/SYSTRAN/faster-whisper) 和 [Whisper large-v3-turbo](https://huggingface.co/mobiuslabsgmbh/faster-whisper-large-v3-turbo/tree/0a363e9161cbc7ed1431c9597a8ceaf0c4f78fcf)。模型和样音由 [`models.py`](models.py) 从固定版本下载，具体使用条款见各上游项目。
