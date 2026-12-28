# XQC ANYTHING

在 Windows 上用鼠标或键盘听写中英文。默认自动判断中英混说和连续英语，也可手动选择纯英语。把光标放到输入框，按一下听写键，看到红点后开始说话。文字会陆续出现，再按一次就可以停下来检查。

**[下载 Windows x64 版](https://github.com/YixiaJack/XQC-ANYTHING/releases/latest/download/XQC-ANYTHING-Windows-x64.zip)**　·　[安装](#安装)　·　[听写语言](#听写语言)　·　[按键设置](#按键设置)　·　[自定义词表](#自定义词表)　·　[故障排查](#故障排查)

![首次启动时的听写设置窗口](docs/shortcuts.png)

## 安装

1. 将 [Windows 版 ZIP](https://github.com/YixiaJack/XQC-ANYTHING/releases/latest/download/XQC-ANYTHING-Windows-x64.zip) 完整解压到可写的固定目录，双击 **`XqcAnything.exe`**。第一次打开就能选择听写键和回车键。
2. 启用语音识别需要 [Python 3.11 x64](https://www.python.org/downloads/release/python-3119/)。如果还没安装，请先安装并保留 Python Launcher。
3. 点击 **安装并启用**。程序会在解压目录创建独立环境，从 PyPI 安装依赖，并从 Hugging Face 下载约 273 MB 的双语和英文模型。模型通过 SHA-256 校验后，程序会运行自检并进入系统托盘。
4. 打开空白记事本，按听写键试用。以后直接启动 `XqcAnything.exe` 即可。默认使用 CPU，安装完成后可离线听写，无需 API 密钥。

请保留整个解压目录。Windows 发行包中的程序未签名。若想[下载源码](https://github.com/YixiaJack/XQC-ANYTHING/archive/refs/heads/main.zip)自行编译，可在 Windows 10 或 11 x64 上双击 `install.cmd`。脚本调用 .NET Framework 4.x 自带的 C# 编译器，看到 `Checks passed` 后再运行 `XqcAnything.exe`。

## 听写语言

双击托盘图标，或右击图标选择“听写语言”。切换在下次开始听写时生效，重启后会保留。升级时会沿用 v1.1 的按键。

| 模式 | 什么时候用 |
| --- | --- |
| **中英自动**（默认） | 中文里穿插英文名词，或者有时说整句英语。程序根据当前语段判断使用双语或英文模型 |
| **English · 纯英语** | 连续说英文、口述邮件或会议笔记。优先使用专用英文模型，适合不想让英文被写成汉字的情况 |
| **双语快速** | 想尽快看到文字，或者电脑资源有限。只使用双语模型输出，沿用原版的流式策略 |

自动和纯英语模式会短暂保留句尾几个词来判断拼写。可选 GPU 纠词会参考更多上下文，因此出字可能稍晚。切换语言时可以在句子之间稍作停顿。已写入其他应用的文字不会自动回删。人名、缩写和少见术语仍可能识别错误，发送前请检查。

## 按键设置

点击任一按键右侧的下拉箭头，可以选鼠标后侧键、前侧键或中键。没有侧键的鼠标也可以用。

- **键盘快捷键**　选“录入键盘快捷键”，然后按下想用的组合，例如 `Ctrl + Shift + D`。也可单独按 `F1` 至 `F11` 或 `F13` 至 `F24`。字母和数字需搭配 Ctrl 或 Alt。按 Esc 取消录入。
- **只听写**　把“回车发送”设为“不绑定”，输入完成后自己确认发送。
- **以后改键**　双击系统托盘里的绿色声波图标，或右击选择“听写设置”。取消勾选“每次启动时显示此窗口”后，下次启动会直接使用上次保存的按键。
- **按键冲突**　两个动作不能用同一个键。若其他程序已占用所选的键盘快捷键，保存时会提示重新选择。点击“恢复默认”可恢复两项鼠标映射。

> [!IMPORTANT]
> 绑定的回车键在空闲时也会直接回车，在聊天窗口可能发送消息，在终端可能执行命令。只想输入文字时，请将“回车发送”设为“不绑定”。

## 默认操作

| 操作 | 效果 |
| --- | --- |
| 鼠标后侧键 · XButton1 | 开始或结束听写，保留文字 |
| 鼠标前侧键 · XButton2 | 听写中先结束、等文字写完再按回车。空闲时直接回车 |
| 按住 Shift 再按已绑定的鼠标键 | 临时使用该鼠标键的原有功能 |
| 左击屏幕底部的计时条 | 结束听写，保留文字 |
| 右击计时条 | 取消剩余识别和回车，已输入的文字会保留 |
| 右击托盘图标 | 更改按键、暂停映射、切换登录自启或退出 |

单次听写最长 5 分钟。切走窗口或打开按键设置会取消后续输入，已经写入的内容不会撤回。网页和自绘控件可能共用同一个窗口句柄，听写中请保持光标位置，输入敏感信息前请先暂停映射。

下载中断可重新安装，服务器支持断点续传时会从已下载的位置继续。更新前请先从托盘退出。按键偏好保存在 `%LOCALAPPDATA%\XQC-ANYTHING\shortcuts.ini`，更换版本后仍会保留。卸载时先关闭登录自启并退出，再删除解压目录。如需清除按键偏好，可一并删除该设置文件。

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
- 辅助模型只在本机检查最近最多 12 秒的音频。中英混说时结合上下文和词表核对专名。整句英文中，普通词的纠正还要求两个识别器对该词及前后词达成一致。GPU 模块启动时检查首张显卡的可用显存是否超过 5 GiB，运行时不足 3 GiB 会退出，CPU 仍可听写。创建空文件 `cpu-only.flag` 并重启即可停用辅助模型。

## 数据与隐私

安装完成后，语音识别在本机运行。按下听写键开始听写时才打开麦克风。键盘快捷键使用 Windows 的全局热键注册功能，只接收选定快捷键的通知。程序不保存录音和听写历史，使用 Windows `SendInput` 输入文字，不经过剪贴板。文字进入目标应用后由该应用处理。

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

# 运行单元测试。Windows 上也会编译并检查按键保存、冲突检测和释放
py -3.11 -m unittest discover -s tests -v
```

[`XqcAnything.cs`](XqcAnything.cs) 处理鼠标映射、托盘、浮窗和文字输入。[`ShortcutDialog.cs`](ShortcutDialog.cs) 提供按键设置和首次安装界面。[`Shortcuts.cs`](Shortcuts.cs) 保存按键配置并向 Windows 注册快捷键。[`stream.py`](stream.py) 负责音频采集和流式识别。[`bilingual.py`](bilingual.py) 选择中英文结果，核对专名并逐步输出稳定的文字。[`vocabulary.py`](vocabulary.py) 处理热词和原版快速模式。[`turbo.py`](turbo.py) 是可选的 GPU 辅助进程。

流式识别使用 [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx)、[专用英文 Zipformer](https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-en-2023-06-26/tree/672fbf1b30579d6585301139bb363f42a0ad4a24) 和 [中英双语 Zipformer](https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/tree/98590b7ed6443e77b714204da2757d75e1a642f4)。可选模块使用 [faster-whisper](https://github.com/SYSTRAN/faster-whisper) 和 [Whisper large-v3-turbo](https://huggingface.co/mobiuslabsgmbh/faster-whisper-large-v3-turbo/tree/0a363e9161cbc7ed1431c9597a8ceaf0c4f78fcf)。模型和样音由 [`models.py`](models.py) 从固定版本下载，具体使用条款见各上游项目。
