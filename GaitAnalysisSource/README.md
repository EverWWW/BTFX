# 步态分析算法源码

这里维护中原工学院 0901 交付的 Python 算法。上位机的发布文件仍在
[BTFX/gait_analysis_gpu](../BTFX/gait_analysis_gpu)，两处分别用于开发和运行部署。

- `gait_analysis_gpu1.2.py` 是算法入口。
- `requirements.txt` 是交付的主要依赖版本。
- `templates/` 存放交付的 TOML 模板，调试时复制后再填写视频路径和输出目录。
- `gait_source_repacked.spec` 是本机双视角 CUDA 验证使用的 PyInstaller 打包配置。

## 源码调试

本机已建 Conda 环境 `sports2d_gpu`（Python 3.10）。在本目录的 PowerShell 终端执行：

```powershell
New-Item -ItemType Directory -Force .\test-run | Out-Null
Copy-Item -LiteralPath .\templates\Config_side.toml, .\templates\Config_front.toml -Destination .\test-run
Set-Location .\test-run
```

在 `test-run` 内编辑两个配置，分别填写正、侧面 `video_input`，并将两份
`result_dir` 设为相同的输出目录。源码按当前工作目录读取配置。

```powershell
conda run --no-capture-output -n sports2d_gpu python -u ..\gait_analysis_gpu1.2.py
```

现有验证环境的 PyTorch 2.11.0+cu128 来自本机已部署算法，另补齐对应源码版本的
`torchgen`。重建环境时优先按依赖清单使用官方 Windows x64 wheel，并安装
PyInstaller 6.22.3。若 CPU 版 ONNX Runtime 覆盖了 GPU 版，重新安装 GPU 版后
以 Sports2D 日志中的实际推理设备为准。

## 打包和独立验证

回到 `GaitAnalysisSource` 目录运行：

```powershell
conda run --no-capture-output -n sports2d_gpu python -m PyInstaller --distpath dist --workpath build .\gait_source_repacked.spec
```

将调试用的两个 TOML 副本放到 `dist\gait_source_repacked`，设置独立的输出目录，
进入该目录直接运行 `gait_source_repacked.exe`。检查完成进度、GPU 日志、
`result.json` 和 `joint_angle.csv`。部署时 EXE 和同目录的 `_internal` 配套使用。

双视角分析的 `result.json` 可包含 `frontal_plane_estimates`（方法 `frontal_2d_v2`）。
该字段基于正面视频关键点及侧面视频识别的支撑期。髋部可记录单个片段的偏向，
足踝仅记录画面中的倾斜线索，不将其标为解剖学上的内翻或外翻。
无有效片段或时间轴不匹配时保留原因，不将缺失数据记为未见偏向。
