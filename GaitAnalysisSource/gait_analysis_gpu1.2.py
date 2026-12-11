import subprocess
import os

# 降低 ONNX Runtime 日志等级，屏蔽非致命 warning
os.environ["ORT_LOG_SEVERITY_LEVEL"] = "4"
# 禁用彩色终端输出，避免控制台出现 ANSI 乱码
os.environ["NO_COLOR"] = "1"

import json
import contextlib
import numpy as np
import pandas as pd
from scipy.signal import butter, filtfilt, find_peaks
from datetime import datetime
import sys
import time
import warnings
import tkinter as tk
from tkinter import messagebox
import toml
import csv
from pathlib import Path
from frontal_plane_estimates import estimate_frontal_plane

warnings.filterwarnings("ignore", category=UserWarning)

# ===================== GPU 预加载与输出屏蔽 =====================
_ORT_GPU_PREPARED = False


def prepare_onnxruntime_gpu():
    global _ORT_GPU_PREPARED
    if _ORT_GPU_PREPARED:
        return
    """
    为 ONNX Runtime CUDAExecutionProvider 预加载 CUDA / cuDNN / MSVC DLL。
    解决 get_available_providers() 能看到 CUDAExecutionProvider，
    但实际运行 Sports2D 时 Failed to create CUDAExecutionProvider 的问题。
    """
    import site

    # 1. 手动把 pip 安装的 NVIDIA DLL 目录加入 Windows DLL 搜索路径
    try:
        site_packages = site.getsitepackages()[0]
        nvidia_base = os.path.join(site_packages, "nvidia")

        dll_dirs = [
            os.path.join(nvidia_base, "cuda_runtime", "bin"),
            os.path.join(nvidia_base, "cublas", "bin"),
            os.path.join(nvidia_base, "cudnn", "bin"),
            os.path.join(nvidia_base, "cuda_nvrtc", "bin"),
            os.path.join(nvidia_base, "cufft", "bin"),
            os.path.join(nvidia_base, "curand", "bin"),
            os.path.join(nvidia_base, "cusolver", "bin"),
            os.path.join(nvidia_base, "cusparse", "bin"),
        ]

        for dll_dir in dll_dirs:
            if os.path.isdir(dll_dir):
                os.add_dll_directory(dll_dir)
                os.environ["PATH"] = dll_dir + os.pathsep + os.environ.get("PATH", "")
                print(f"已加入 DLL 搜索路径: {dll_dir}")
    except Exception as e:
        print(f"添加 NVIDIA DLL 路径时出现警告: {e}")

    # 2. 先 import torch，让 PyTorch 自带/依赖的 CUDA DLL 进入当前进程
    try:
        import torch
        print("PyTorch version:", torch.__version__)
        print("PyTorch CUDA available:", torch.cuda.is_available())
        if torch.cuda.is_available():
            print("GPU device:", torch.cuda.get_device_name(0))
    except Exception as e:
        print(f"PyTorch CUDA 检测失败: {e}")

    # 3. 使用 ONNX Runtime 官方 preload_dlls
    try:
        import onnxruntime as ort
        print("ONNX Runtime version:", ort.__version__)
        print("ONNX Runtime providers before preload:", ort.get_available_providers())

        if hasattr(ort, "preload_dlls"):
            ort.preload_dlls(cuda=True, cudnn=True, msvc=True)
            print("ONNX Runtime CUDA/cuDNN/MSVC DLL preload 完成")
        else:
            print("当前 onnxruntime 版本不支持 preload_dlls，请升级 onnxruntime-gpu")

        print("ONNX Runtime providers after preload:", ort.get_available_providers())

        _ORT_GPU_PREPARED = True

    except Exception as e:
        raise RuntimeError(f"ONNX Runtime GPU DLL 预加载失败: {e}")


@contextlib.contextmanager
def suppress_native_output():
    """
    屏蔽 Python 层和 C/C++ 原生库写入的 stdout/stderr。
    用于屏蔽 ONNX Runtime C++ 层 warning 乱码。
    """
    with open(os.devnull, "w") as devnull:
        old_stdout_fd = os.dup(1)
        old_stderr_fd = os.dup(2)
        try:
            sys.stdout.flush()
            sys.stderr.flush()

            os.dup2(devnull.fileno(), 1)
            os.dup2(devnull.fileno(), 2)

            with contextlib.redirect_stdout(devnull), contextlib.redirect_stderr(devnull):
                yield
        finally:
            sys.stdout.flush()
            sys.stderr.flush()

            os.dup2(old_stdout_fd, 1)
            os.dup2(old_stderr_fd, 2)

            os.close(old_stdout_fd)
            os.close(old_stderr_fd)


# ===================== 读取配置文件通用函数 =====================
def get_config_value(config_file, key, default=None, base_key="base"):
    """
    从TOML配置文件读取指定键的值
    :param config_file: 配置文件路径
    :param key: 要读取的键名
    :param default: 默认值
    :param base_key: 基础层级名称
    :return: 读取到的值或默认值
    """
    try:
        with open(config_file, 'r', encoding='utf-8') as f:
            config = toml.load(f)
        # 先尝试根层级
        if key in config:
            return config[key]
        # 再尝试base层级
        elif base_key in config and key in config[base_key]:
            return config[base_key][key]
        else:
            print(f"警告：{config_file}中未找到{key}配置，使用默认值: {default}")
            return default
    except Exception as e:
        print(f"警告：读取{key}配置失败 - {str(e)}，使用默认值: {default}")
        return default


# ===================== 读取结果保存路径 =====================
def get_result_dir_from_config(config_file="Config_side.toml"):
    """从配置文件读取result_dir，返回绝对路径"""
    default_dir = "gait_analysis_results"
    result_dir = get_config_value(config_file, "result_dir", default_dir)
    # 转换为绝对路径
    if not os.path.isabs(result_dir):
        # 相对于配置文件所在目录
        config_dir = os.path.dirname(os.path.abspath(config_file))
        result_dir = os.path.join(config_dir, result_dir)
    # 创建目录（如果不存在）
    os.makedirs(result_dir, exist_ok=True)
    return result_dir


# 从配置文件读取结果目录
OUTPUT_DIR = get_result_dir_from_config("Config_side.toml")


# ===================== 读取TOML配置文件并提取视频名称 =====================
def get_video_name_from_toml(config_file):
    """读取TOML配置文件中的video_input，返回不带后缀的视频名称"""
    try:
        with open(config_file, 'r', encoding='utf-8') as f:
            config = toml.load(f)
        base_config = config.get('base', {})
        video_input = base_config.get('video_input', config.get('video_input', ''))
        if isinstance(video_input, list):
            if len(video_input) == 0:
                raise ValueError(f"{config_file} 中video_input是空列表")
            video_path = video_input[0]
        else:
            video_path = str(video_input).strip()
        if not video_path or video_path.lower() == 'webcam':
            raise ValueError(f"{config_file} 中video_input配置为空或为webcam，无法提取视频名称")
        file_name = os.path.basename(video_path)
        video_name = os.path.splitext(file_name)[0]
        return video_name
    except toml.TomlDecodeError as e:
        raise ValueError(f"{config_file} 语法错误：{str(e)}")
    except Exception as e:
        send_status(...)
        print(f"运行 {config_name} 时发生错误: {str(e)}")
        # 不再弹窗，只记录错误
        return False


# ===================== 发送状态（仅输出到stdout） =====================
def send_status(task_id, status, progress, stage, message=None, error=None):
    data = {
        "task_id": task_id,
        "status": status,
        "progress_percent": progress,
        "current_stage": stage,
        "message": message,
        "error": error,
        "timestamp": datetime.now().strftime("%Y-%m-%d %H:%M:%S")
    }
    try:
        sys.__stdout__.write(json.dumps(data, ensure_ascii=False) + "\n")
        sys.__stdout__.flush()
    except Exception:
        pass


# ===================== 日志记录 =====================
class Logger:
    def __init__(self, log_path):
        self.log_file = open(log_path, 'w', encoding='utf-8')
        self.console = sys.stdout

    def write(self, message):
        self.log_file.write(message)
        self.log_file.flush()

    def flush(self):
        self.log_file.flush()

    def close(self):
        self.log_file.close()


# ===================== 运行单次sports2d =====================
def run_sports2d_for_config(task_id, config_name, config_file, required_dirs, required_files,
                            progress_start, progress_end, stage_msg, stage_ok, msg_start, msg_ok):
    """执行一次 sports2d 分析，并检查生成的文件。返回 True 表示成功，False 表示失败。"""
    try:
        send_status(task_id, "processing", progress_start, stage_msg, msg_start)
        print(f"开始运行 sports2d --config {config_file} ...")

        # 关键：必须在导入 Sports2D 前预加载 CUDA/cuDNN/MSVC DLL
        prepare_onnxruntime_gpu()

        from Sports2D.Sports2D import main
        config_path = os.path.abspath(config_file)
        sys.argv = ["sports2d", "--config", config_path]

        with suppress_native_output():
            main()

        print(f"{config_name} 命令执行成功")

        for d in required_dirs:
            if not os.path.exists(d):
                raise FileNotFoundError(f"生成失败：未找到文件夹 {d}")
        missing = [f for f in required_files if not os.path.exists(f)]
        if missing:
            raise FileNotFoundError(f"生成失败：缺失文件 {', '.join(missing)}")

        print(f"{config_name} 所有必要文件生成完成")
        send_status(task_id, "processing", progress_end, stage_ok, msg_ok)
        return True
    except Exception as e:
        send_status(...)
        print(f"运行 {config_name} 时发生错误: {str(e)}")
        # 不再弹窗，只记录错误
        return False


# ===================== 读取TRC =====================
def read_trc_file(trc_path):
    with open(trc_path, 'r') as f:
        lines = f.readlines()
    fs = float(lines[2].strip().split()[0])
    df = pd.read_csv(trc_path, skiprows=3, delimiter='\t', encoding='utf-8', on_bad_lines='skip')
    return df, fs


def get_fps_from_trc(trc_path):
    try:
        with open(trc_path, 'r', encoding='gbk') as f:
            lines = f.readlines()
            if len(lines) < 3:
                raise ValueError("TRC文件行数不足，无法读取采样频率")
            fps_str = lines[2].strip().split('\t')[1]
            fps = float(fps_str)
            return fps
    except Exception as e:
        raise ValueError(f"读取TRC文件采样频率失败: {str(e)}")


# ===================== 向量夹角计算 =====================
def calc_angle(v1, v2):
    v1 = np.asarray(v1, dtype=float)
    v2 = np.asarray(v2, dtype=float)

    if np.any(np.isnan(v1)) or np.any(np.isnan(v2)):
        return np.nan

    n1 = np.linalg.norm(v1)
    n2 = np.linalg.norm(v2)

    if n1 < 1e-6 or n2 < 1e-6:
        return np.nan

    cos_theta = np.dot(v1, v2) / (n1 * n2)
    cos_theta = np.clip(cos_theta, -1.0, 1.0)

    return np.degrees(np.arccos(cos_theta))


# ===================== 读取 Sports2D px trc =====================
def read_px_trc(trc_path):
    df = pd.read_csv(
        trc_path,
        sep='\t',
        skiprows=4,
        encoding='gbk'
    )

    cols = list(df.columns)

    rename_map = {}

    markers = [
        "Hip", "RHip", "RKnee", "RAnkle", "RBigToe",
        "LHip", "LKnee", "LAnkle", "LBigToe",
        "Neck", "RShoulder", "LShoulder"
    ]

    idx = 2

    for m in markers:
        rename_map[cols[idx]] = f"{m}_x"
        rename_map[cols[idx + 1]] = f"{m}_y"
        idx += 3

    df = df.rename(columns=rename_map)

    return df


# ===================== 侧面角度计算 =====================
def calculate_side_angles(side_px_trc):
    """从侧面TRC文件计算关节角度"""
    df = pd.read_csv(
        side_px_trc,
        sep='\t',
        skiprows=4,
        encoding='gbk'
    )

    results = []

    for _, row in df.iterrows():
        # ===== 直接按Excel列映射 =====
        RHip = np.array([row.iloc[5], row.iloc[6]])
        RKnee = np.array([row.iloc[8], row.iloc[9]])
        RAnkle = np.array([row.iloc[11], row.iloc[12]])
        RBigToe = np.array([row.iloc[14], row.iloc[15]])

        LHip = np.array([row.iloc[23], row.iloc[24]])
        LKnee = np.array([row.iloc[26], row.iloc[27]])
        LAnkle = np.array([row.iloc[29], row.iloc[30]])
        LBigToe = np.array([row.iloc[32], row.iloc[33]])

        RShoulder = np.array([row.iloc[50], row.iloc[51]])
        LShoulder = np.array([row.iloc[59], row.iloc[60]])

        # ===== 髋关节 =====
        left_hip = calc_angle(
            LHip - LShoulder,
            LKnee - LHip
        )

        right_hip = calc_angle(
            RHip - RShoulder,
            RKnee - RHip
        )

        # ===== 膝关节 =====
        left_knee = calc_angle(
            LKnee - LHip,
            LAnkle - LKnee
        )

        right_knee = calc_angle(
            RKnee - RHip,
            RAnkle - RKnee
        )

        # ===== 踝关节 =====
        left_ankle = calc_angle(
            LAnkle - LKnee,
            LBigToe - LAnkle
        )

        right_ankle = calc_angle(
            RAnkle - RKnee,
            RBigToe - RAnkle
        )

        results.append({
            "right ankle": right_ankle,
            "left ankle": left_ankle,
            "right knee": right_knee,
            "left knee": left_knee,
            "right hip": right_hip,
            "left hip": left_hip
        })

    return pd.DataFrame(results)


# ===================== 正面角度计算 =====================
def calculate_front_angles(front_px_trc):
    """从正面TRC文件计算关节角度"""
    df = pd.read_csv(
        front_px_trc,
        sep='\t',
        skiprows=4,
        encoding='gbk'
    )

    results = []

    for _, row in df.iterrows():
        Sacrum = np.array([
            row.iloc[2],
            row.iloc[3]
        ])

        RShoulder = np.array([
            row.iloc[50],
            row.iloc[51]
        ])

        LShoulder = np.array([
            row.iloc[59],
            row.iloc[60]
        ])

        RHip = np.array([
            row.iloc[5],
            row.iloc[6]
        ])

        LHip = np.array([
            row.iloc[23],
            row.iloc[24]
        ])

        shoulder_center = (
                                  RShoulder + LShoulder
                          ) / 2.0

        dx = Sacrum[0] - shoulder_center[0]
        dy = Sacrum[1] - shoulder_center[1]

        trunk_angle = np.degrees(
            np.arccos(
                np.clip(
                    dy / np.sqrt(dx ** 2 + dy ** 2),
                    -1.0,
                    1.0
                )
            )
        )

        pelvis_angle = np.degrees(
            np.arctan2(
                LHip[1] - RHip[1],
                LHip[0] - RHip[0]
            )
        )

        results.append({
            "pelvis": pelvis_angle,
            "trunk": trunk_angle
        })

    return pd.DataFrame(results)


# ===================== 滤波、Zeni检测、支撑区间等函数 =====================
def butter_lowpass_filter(data, cutoff=6, fs=100, order=2):
    data = np.asarray(data, dtype=np.float64)
    if len(data) < 20:
        return data
    nyq = 0.5 * fs
    normal_cutoff = cutoff / nyq
    b, a = butter(order, normal_cutoff, btype='low', analog=False)
    return filtfilt(b, a, data)


def detect_side(heel_x, toe_x, sacrum_x, fs, direction='left_to_right'):
    h_filt = butter_lowpass_filter(heel_x, fs=fs)
    t_filt = butter_lowpass_filter(toe_x, fs=fs)
    s_filt = butter_lowpass_filter(sacrum_x, fs=fs)
    rel_heel = h_filt - s_filt
    rel_toe = t_filt - s_filt
    min_dist = int(fs * 0.6)
    if direction == 'left_to_right':
        hs_thresh = np.mean(rel_heel) + np.std(rel_heel)
        to_thresh = np.mean(rel_toe) - np.std(rel_toe)
        hs, _ = find_peaks(rel_heel, distance=min_dist, height=hs_thresh)
        to, _ = find_peaks(-rel_toe, distance=min_dist, height=-to_thresh)
    else:  # right_to_left
        hs_thresh = np.mean(rel_heel) - np.std(rel_heel)
        to_thresh = np.mean(rel_toe) + np.std(rel_toe)
        hs, _ = find_peaks(-rel_heel, distance=min_dist, height=-hs_thresh)
        to, _ = find_peaks(rel_toe, distance=min_dist, height=to_thresh)
    n = len(rel_heel)
    hs = hs[
        (hs >= int(n * 0.05)) &
        (hs <= int(n * 0.95))
        ]
    to = to[
        (to >= int(n * 0.05)) &
        (to <= int(n * 0.95))
        ]
    return hs, to, rel_heel, rel_toe


def detect_walking_interval(l_toe_x, r_toe_x, fs, speed_th_start=0.10, speed_th_end=0.05, min_sustain_frames=3):
    l_toe_filt = butter_lowpass_filter(l_toe_x, cutoff=6, fs=fs)
    r_toe_filt = butter_lowpass_filter(r_toe_x, cutoff=6, fs=fs)
    dt = 1.0 / fs
    l_speed = np.gradient(l_toe_filt, dt)
    r_speed = np.gradient(r_toe_filt, dt)
    n_frames = len(l_speed)
    start_frame = 0
    for i in range(n_frames - min_sustain_frames + 1):
        if (np.any(np.abs(l_speed[i:i + min_sustain_frames]) > speed_th_start) or
                np.any(np.abs(r_speed[i:i + min_sustain_frames]) > speed_th_start)):
            start_frame = i
            break
    end_frame = n_frames - 1
    for i in range(n_frames - 1, -1, -1):
        if np.abs(l_speed[i]) > speed_th_end or np.abs(r_speed[i]) > speed_th_end:
            end_frame = i
            break
    if start_frame >= end_frame:
        start_frame, end_frame = 0, n_frames - 1
    return start_frame, end_frame, l_speed, r_speed, speed_th_start, speed_th_end


# ===================== 新增：构建含详细时相的步态周期 =====================
def build_cycles_with_phases(lhs, lto, rhs, rto, fs):
    """
    根据左右脚 HS/TO 事件构建每个步态周期的完整时相信息。
    返回 (left_cycles, right_cycles)
    每个周期包含：
        side, cycle_id, start_frame, end_frame, duration_sec,
        phases: [{"name": "first_double_support"|"right_single_support"|"second_double_support"|"left_single_support",
                  "start_frame", "end_frame", "duration_sec"}, ...]
    对于左侧周期，四个相依次为：
        first_double_support  (L_HS → R_TO)
        right_single_support  (R_TO → R_HS)
        second_double_support (R_HS → L_TO)
        left_single_support   (L_TO → next L_HS)
    对于右侧周期，四个相依次为：
        first_double_support  (R_HS → L_TO)
        left_single_support   (L_TO → L_HS)
        second_double_support (L_HS → R_TO)
        right_single_support  (R_TO → next R_HS)
    """
    left_cycles = []
    # 左侧周期：左HS_i 到 左HS_{i+1}
    for i in range(len(lhs) - 1):
        hs_l_start = lhs[i]
        hs_l_end = lhs[i + 1]

        # 找右TO（在hs_l_start之后，hs_l_end之前）
        rto_candidates = rto[(rto > hs_l_start) & (rto < hs_l_end)]
        if len(rto_candidates) == 0:
            continue
        rto_val = rto_candidates[0]

        # 找右HS（在rto_val之后，hs_l_end之前）
        rhs_candidates = rhs[(rhs > rto_val) & (rhs < hs_l_end)]
        if len(rhs_candidates) == 0:
            continue
        rhs_val = rhs_candidates[0]

        # 找左TO（在rhs_val之后，hs_l_end之前）
        lto_candidates = lto[(lto > rhs_val) & (lto < hs_l_end)]
        if len(lto_candidates) == 0:
            continue
        lto_val = lto_candidates[0]

        phases = [
            {"name": "first_double_support",
             "start_frame": int(hs_l_start), "end_frame": int(rto_val),
             "duration_sec": round((rto_val - hs_l_start) / fs, 3)},
            {"name": "right_single_support",
             "start_frame": int(rto_val), "end_frame": int(rhs_val),
             "duration_sec": round((rhs_val - rto_val) / fs, 3)},
            {"name": "second_double_support",
             "start_frame": int(rhs_val), "end_frame": int(lto_val),
             "duration_sec": round((lto_val - rhs_val) / fs, 3)},
            {"name": "left_single_support",
             "start_frame": int(lto_val), "end_frame": int(hs_l_end),
             "duration_sec": round((hs_l_end - lto_val) / fs, 3)}
        ]
        duration = (hs_l_end - hs_l_start) / fs
        left_cycles.append({
            "side": "left",
            "cycle_id": i + 1,
            "start_frame": int(hs_l_start),
            "end_frame": int(hs_l_end),
            "duration_sec": round(duration, 3),
            "phases": phases
        })

    right_cycles = []
    # 右侧周期：右HS_i 到 右HS_{i+1}
    for i in range(len(rhs) - 1):
        hs_r_start = rhs[i]
        hs_r_end = rhs[i + 1]

        # 找左TO（在hs_r_start之后，hs_r_end之前）
        lto_candidates = lto[(lto > hs_r_start) & (lto < hs_r_end)]
        if len(lto_candidates) == 0:
            continue
        lto_val = lto_candidates[0]

        # 找左HS（在lto_val之后，hs_r_end之前）
        lhs_candidates = lhs[(lhs > lto_val) & (lhs < hs_r_end)]
        if len(lhs_candidates) == 0:
            continue
        lhs_val = lhs_candidates[0]

        # 找右TO（在lhs_val之后，hs_r_end之前）
        rto_candidates = rto[(rto > lhs_val) & (rto < hs_r_end)]
        if len(rto_candidates) == 0:
            continue
        rto_val = rto_candidates[0]

        phases = [
            {"name": "first_double_support",
             "start_frame": int(hs_r_start), "end_frame": int(lto_val),
             "duration_sec": round((lto_val - hs_r_start) / fs, 3)},
            {"name": "left_single_support",
             "start_frame": int(lto_val), "end_frame": int(lhs_val),
             "duration_sec": round((lhs_val - lto_val) / fs, 3)},
            {"name": "second_double_support",
             "start_frame": int(lhs_val), "end_frame": int(rto_val),
             "duration_sec": round((rto_val - lhs_val) / fs, 3)},
            {"name": "right_single_support",
             "start_frame": int(rto_val), "end_frame": int(hs_r_end),
             "duration_sec": round((hs_r_end - rto_val) / fs, 3)}
        ]
        duration = (hs_r_end - hs_r_start) / fs
        right_cycles.append({
            "side": "right",
            "cycle_id": i + 1,
            "start_frame": int(hs_r_start),
            "end_frame": int(hs_r_end),
            "duration_sec": round(duration, 3),
            "phases": phases
        })

    return left_cycles, right_cycles


# ===================== 修改后的 get_trc_valid_frames：默认检查所有数据列 =====================
def get_trc_valid_frames(trc_path, required_columns=None):
    """
    计算TRC文件的有效帧范围（所有指定列均非空）。
    若不指定 required_columns，则默认检查所有数据列（从第2列开始）。
    :param trc_path: TRC文件路径
    :param required_columns: 需要检查的列索引列表，若为None则使用所有数据列
    :return: (first_valid_frame, last_valid_frame) 或 (None, None)
    """
    try:
        df = pd.read_csv(trc_path, sep='\t', skiprows=4, encoding='gbk', on_bad_lines='skip')

        if df.empty:
            return None, None

        # 若未指定列，则使用所有数据列（跳过前两列：帧号和时刻）
        if required_columns is None:
            # 确保列数足够
            if len(df.columns) < 3:
                return None, None
            required_columns = list(range(2, len(df.columns)))

        # 检查必要列是否存在
        max_col = max(required_columns)
        if len(df.columns) <= max_col:
            return None, None

        # 筛选有效行（非空值）
        valid_rows = df.dropna(subset=[df.columns[i] for i in required_columns])

        if valid_rows.empty:
            return None, None

        # 获取有效帧范围
        first_valid = valid_rows.index.min()
        last_valid = valid_rows.index.max()

        return int(first_valid), int(last_valid)
    except Exception as e:
        print(f"计算TRC有效帧失败: {str(e)}")
        return None, None


# ===================== 保存结果 =====================
def save_results(
        task_id, patient_info, video_info, gait_cycle, gait_events,
        spatiotemporal, joint_angles, segment_angles,
        left_stride_mean, right_stride_mean,
        joint_angle_df,
        side_trc_valid_frames=None,
        front_trc_valid_frames=None,
        frontal_plane_estimates=None
):
    """
    保存分析结果。
    """
    result_data = {
        "task_id": task_id,
        "patient_info": patient_info,
        "video_info": video_info,
        "gait_cycle": gait_cycle,
        "gait_events": gait_events,
        "spatiotemporal_parameters": spatiotemporal,
        "joint_angles": joint_angles,
        "segment_angles": segment_angles,
        "left_stride_mean_m": round(left_stride_mean, 3),
        "right_stride_mean_m": round(right_stride_mean, 3),
        "side_trc_first_valid_frame": side_trc_valid_frames[0] if side_trc_valid_frames else None,
        "side_trc_last_valid_frame": side_trc_valid_frames[1] if side_trc_valid_frames else None,
        "front_trc_first_valid_frame": front_trc_valid_frames[0] if front_trc_valid_frames else None,
        "front_trc_last_valid_frame": front_trc_valid_frames[1] if front_trc_valid_frames else None
    }

    if frontal_plane_estimates is not None:
        result_data["frontal_plane_estimates"] = frontal_plane_estimates

    # 清理NaN值
    def clean_nan(obj):
        if isinstance(obj, dict):
            return {k: clean_nan(v) for k, v in obj.items()}
        elif isinstance(obj, list):
            return [clean_nan(v) for v in obj]
        elif isinstance(obj, float) and np.isnan(obj):
            return None
        return obj

    result_data = clean_nan(result_data)

    # 保存 JSON
    with open(os.path.join(OUTPUT_DIR, "result.json"), 'w', encoding='utf-8') as f:
        json.dump(result_data, f, ensure_ascii=False, indent=2)

    # 保存关节角度CSV
    C_COLS = ["right ankle", "left ankle", "right knee", "left knee", "right hip", "left hip"]
    Z_COLS = ["pelvis", "trunk"]
    OUT_COLS = ["frame"] + C_COLS + Z_COLS

    csv_path = Path(os.path.join(OUTPUT_DIR, "joint_angle.csv"))
    out_df = joint_angle_df.copy()
    out_df.insert(0, "frame", np.arange(len(out_df)))
    out_df.to_csv(csv_path, index=False, encoding="utf-8-sig")

    print(f"\n结果已保存至: {OUTPUT_DIR}")
    print("   - result.json")
    print(f"   - joint_angle.csv (总帧数: {len(joint_angle_df)})")
    print("   - log.txt")


# ===================== 读取身高配置的辅助函数 =====================
def get_exe_root_path():
    """获取 exe 运行根目录（无论是否打包）"""
    if getattr(sys, 'frozen', False):
        # 打包成 exe 后：返回 exe 所在目录
        return os.path.dirname(sys.executable)
    else:
        # 开发模式：返回脚本所在目录
        return os.path.dirname(os.path.abspath(__file__))


def get_first_person_height_from_config(config_file="Config_side.toml"):
    """从指定的TOML配置文件中读取first_person_height，返回浮点数，默认1.75"""
    default_height = 1.75
    try:
        root_path = get_exe_root_path()
        config_path = os.path.join(root_path, config_file)
        if not os.path.exists(config_path):
            print(f"警告：未找到配置文件 {config_path}，使用默认身高 {default_height}m")
            return default_height
        with open(config_path, 'r', encoding='utf-8') as f:
            config = toml.load(f)
        if "first_person_height" in config:
            height = float(config["first_person_height"])
            print(f"从{config_file}读取到身高配置：{height}m")
            return height
        elif "base" in config and "first_person_height" in config["base"]:
            height = float(config["base"]["first_person_height"])
            print(f"从{config_file}[base]读取到身高配置：{height}m")
            return height
        else:
            print(f"警告：{config_file}中未找到first_person_height配置，使用默认身高 {default_height}m")
            return default_height
    except (toml.TomlDecodeError, ValueError, KeyError) as e:
        print(f"警告：读取身高配置失败 - {str(e)}，使用默认身高 {default_height}m")
        return default_height


# ===================== 主分析 =====================
def main_analysis(task_id, side_video_name, front_video_name=None):
    """步态分析主函数，front_video_name 为 None 时表示无正面数据"""
    # TRC文件路径
    side_sports2d_dir = os.path.join(OUTPUT_DIR, f"{side_video_name}_Sports2D")
    side_trc_path = os.path.join(side_sports2d_dir, f"{side_video_name}_Sports2D_m_person00.trc")
    side_px_trc_path = os.path.join(side_sports2d_dir, f"{side_video_name}_Sports2D_px_person00.trc")

    # 初始化TRC有效帧变量
    side_trc_valid_frames = None
    front_trc_valid_frames = None

    try:
        # 读取采样频率
        fps = get_fps_from_trc(side_trc_path)
        print(f"从TRC文件读取到采样频率: {fps} FPS")
    except Exception as e:
        print(f"读取TRC采样频率失败，使用默认值30 FPS: {str(e)}")
        fps = 30

    # 发送状态
    event_progress = 75 if front_video_name is None else 80
    send_status(task_id, "processing", event_progress, "gait_event_detection", "Detecting Heel Strike and Toe-Off")
    time.sleep(1)

    try:
        # 读取TRC文件
        df, fs = read_trc_file(side_trc_path)
        print("TRC文件读取成功")

        # 计算侧面TRC有效帧范围（检查所有数据列）
        side_trc_valid_frames = get_trc_valid_frames(side_px_trc_path)  # 不传参数，使用默认所有数据列
        print(f"侧面TRC有效帧范围: {side_trc_valid_frames}")

    except Exception as e:
        send_status(task_id, "failed", event_progress, "gait_event_detection", "读取TRC文件失败", str(e))
        print(f"读取TRC文件失败: {str(e)}")
        return

    # 数据清理
    df_clean = df.dropna(subset=df.columns[[0, 2, 14, 20, 32, 38]])
    frame_indices = np.arange(len(df_clean))
    time_sec = frame_indices / fps
    x_sacrum = pd.to_numeric(df_clean.iloc[:, 2], errors='coerce').values
    x_r_heel = pd.to_numeric(df_clean.iloc[:, 20], errors='coerce').values
    x_r_toe = pd.to_numeric(df_clean.iloc[:, 14], errors='coerce').values
    x_l_heel = pd.to_numeric(df_clean.iloc[:, 38], errors='coerce').values
    x_l_toe = pd.to_numeric(df_clean.iloc[:, 32], errors='coerce').values

    # 自动判断行走方向
    sacrum_displacement = np.mean(np.diff(x_sacrum))
    walk_direction = "left_to_right" if sacrum_displacement >= 0 else "right_to_left"
    print(f"检测到行走方向: {walk_direction}")

    # 检测步行区间
    start_frame, end_frame, l_speed, r_speed, th_start, th_end = detect_walking_interval(
        x_l_toe, x_r_toe, fps, speed_th_start=0.5, speed_th_end=0.3
    )
    start_time = time_sec[start_frame]
    end_time = time_sec[end_frame]
    total_start_time = time_sec[0]
    total_end_time = time_sec[-1]
    frame_count = len(df_clean)
    duration_sec = total_end_time - total_start_time
    print(f"\n步行区间: 帧 {start_frame}–{end_frame} ({start_time:.3f}–{end_time:.3f} s)")

    # 计算角度数据
    side_angle_df = calculate_side_angles(side_px_trc_path)

    # 处理正面数据
    if front_video_name is not None:
        front_sports2d_dir = os.path.join(OUTPUT_DIR, f"{front_video_name}_Sports2D")
        front_px_trc_path = os.path.join(front_sports2d_dir, f"{front_video_name}_Sports2D_px_person00.trc")

        # 计算正面TRC有效帧范围（检查所有数据列）
        front_trc_valid_frames = get_trc_valid_frames(front_px_trc_path)
        print(f"正面TRC有效帧范围: {front_trc_valid_frames}")

        try:
            front_angle_df = calculate_front_angles(front_px_trc_path)
        except Exception as e:
            print(f"计算正面角度失败，使用空数据: {str(e)}")
            front_angle_df = pd.DataFrame({
                "pelvis": [np.nan] * len(side_angle_df),
                "trunk": [np.nan] * len(side_angle_df)
            })
    else:
        front_angle_df = pd.DataFrame({
            "pelvis": [np.nan] * len(side_angle_df),
            "trunk": [np.nan] * len(side_angle_df)
        })

    # 合并角度数据
    joint_angle_df = pd.concat([side_angle_df, front_angle_df], axis=1)

    # 计算角度统计
    # ========== 确定用于统计的数据区间（步行区间或全部数据） ==========
    if start_frame < end_frame and start_frame >= 0 and end_frame < len(joint_angle_df):
        walking_df = joint_angle_df.iloc[start_frame:end_frame + 1]  # 包含结束帧
        print(f"使用步行区间 {start_frame}~{end_frame} 计算关节角度统计，共 {len(walking_df)} 帧")
    else:
        walking_df = joint_angle_df
        print("警告：步行区间无效，使用全部数据计算关节角度统计")

    # 计算关节角度统计（基于步行区间）
    joint_angles = {}
    for col in ["right ankle", "left ankle", "right knee", "left knee", "right hip", "left hip"]:
        if col in walking_df and not walking_df[col].isna().all():
            joint_angles[col] = {
                "mean": float(walking_df[col].mean()),
                "max": float(walking_df[col].max()),
                "min": float(walking_df[col].min())
            }
        else:
            joint_angles[col] = {"mean": None, "max": None, "min": None}

    # 计算段角度统计（基于步行区间）
    segment_angles = {}
    for col in ["pelvis", "trunk"]:
        if col in walking_df and not walking_df[col].isna().all():
            segment_angles[f"{col}_tilt_deg"] = {
                "mean": float(walking_df[col].mean()),
                "max": float(walking_df[col].max()),
                "min": float(walking_df[col].min())
            }
        else:
            segment_angles[f"{col}_tilt_deg"] = {"mean": None, "max": None, "min": None}

    # 步态事件检测
    rhs, rto, rrel_h, rrel_t = detect_side(x_r_heel, x_r_toe, x_sacrum, fps, direction=walk_direction)
    lhs, lto, lrel_h, lrel_t = detect_side(x_l_heel, x_l_toe, x_sacrum, fps, direction=walk_direction)
    lhs = lhs + 1 if len(lhs) > 0 else lhs
    lto = lto + 1 if len(lto) > 0 else lto
    rhs = rhs + 1 if len(rhs) > 0 else rhs
    rto = rto + 1 if len(rto) > 0 else rto

    # 过滤事件到步行区间
    def filter_events(events, s, e):
        return events[(events >= s) & (events <= e)] if len(events) > 0 else np.array([])

    lhs_filt = filter_events(lhs, start_frame, end_frame)
    lto_filt = filter_events(lto, start_frame, end_frame)
    rhs_filt = filter_events(rhs, start_frame, end_frame)
    rto_filt = filter_events(rto, start_frame, end_frame)

    if len(lhs_filt) < 2 or len(rhs_filt) < 2:
        print("有效事件不足，使用全数据")
        lhs_filt, lto_filt, rhs_filt, rto_filt = lhs, lto, rhs, rto
    lhs, lto, rhs, rto = lhs_filt, lto_filt, rhs_filt, rto_filt

    # ========== 构建步态周期（含详细时相） ==========
    left_cycles, right_cycles = build_cycles_with_phases(lhs, lto, rhs, rto, fps)
    total_cycle_count = len(left_cycles) + len(right_cycles)
    gait_cycle = {
        "left_cycles": left_cycles,
        "right_cycles": right_cycles,
        "total_cycle_count": total_cycle_count
    }

    # ========== 步长、步幅、时空参数 ==========
    all_hs = []
    for f in lhs:
        if f < len(time_sec):
            all_hs.append(('L', f, x_sacrum[f], time_sec[f]))
    for f in rhs:
        if f < len(time_sec):
            all_hs.append(('R', f, x_sacrum[f], time_sec[f]))
    all_hs.sort(key=lambda x: x[1])

    step_lengths = []
    if len(all_hs) >= 2:
        for i in range(1, len(all_hs)):
            dx = abs(all_hs[i][2] - all_hs[i - 1][2])
            step_lengths.append(dx)

    stride_lengths = []
    for i in range(1, len(lhs)):
        stride_lengths.append(abs(x_sacrum[lhs[i]] - x_sacrum[lhs[i - 1]]))
    for i in range(1, len(rhs)):
        stride_lengths.append(abs(x_sacrum[rhs[i]] - x_sacrum[rhs[i - 1]]))

    real_duration = end_time - start_time
    n_steps = len(all_hs)
    cadence = n_steps / real_duration * 60 if real_duration > 0 else 0
    x_start = x_sacrum[start_frame]
    x_end = x_sacrum[end_frame]
    total_distance = abs(x_end - x_start)
    speed = total_distance / real_duration if real_duration > 0 else 0
    avg_step = np.mean(step_lengths) if step_lengths else 0
    avg_stride = np.mean(stride_lengths) if stride_lengths else 0

    left_stride_mean = np.mean([abs(x_sacrum[lhs[i]] - x_sacrum[lhs[i - 1]]) for i in range(1, len(lhs))]) if len(
        lhs) >= 2 else 0
    right_stride_mean = np.mean([abs(x_sacrum[rhs[i]] - x_sacrum[rhs[i - 1]]) for i in range(1, len(rhs))]) if len(
        rhs) >= 2 else 0

    # ========== 总站立时间（非步行期） ==========
    total_frames = len(df_clean)
    total_standing_time_sec = start_frame / fps + (total_frames - 1 - end_frame) / fps
    total_standing_time_sec = round(total_standing_time_sec, 3)

    # ========== 时空参数 ==========
    spatiotemporal = {
        "cadence_step_per_min": round(cadence, 1),
        "gait_velocity_m_per_sec": round(speed, 3),
        "mean_step_length_m": round(avg_step, 3),
        "mean_stride_length_m": round(avg_stride, 3),
        "total_standing_time_sec": total_standing_time_sec,
        "left_support_cycles": [],   # 已废弃，改用 gait_cycle
        "right_support_cycles": []   # 已废弃，改用 gait_cycle
    }

    # 患者信息
    height_m = get_first_person_height_from_config("Config_side.toml")
    patient_info = {
        "height_m": height_m,
        "side_video_name": side_video_name,
        "front_video_name": front_video_name
    }
    video_info = {"fps": float(fps), "duration_sec": round(duration_sec, 3), "frame_count": frame_count}

    gait_events = {
        "left_heel_strike_frames": [int(f) for f in lhs],
        "right_heel_strike_frames": [int(f) for f in rhs],
        "left_toe_off_frames": [int(f) for f in lto],
        "right_toe_off_frames": [int(f) for f in rto]
    }

    frontal_estimates = None
    if front_video_name is not None:
        # Events index the filtered side data, while synchronization uses the full timebase.
        frontal_estimates = estimate_frontal_plane(
            front_px_trc_path,
            side_px_trc_path,
            fps,
            gait_events,
            event_times=pd.to_numeric(df_clean.iloc[:, 1], errors="coerce").to_numpy(),
        )

    # ========== 打印周期详情 ==========
    print("\n" + "=" * 70)
    print(f"步频: {cadence:.1f} 步/分  |  步速: {speed:.3f} m/s")
    print(f"平均步长: {avg_step:.3f} m  |  平均步幅: {avg_stride:.3f} m")
    print(f"左步幅: {left_stride_mean:.3f} m  |  右步幅: {right_stride_mean:.3f} m")
    print(f"总站立时间（非步行期）: {total_standing_time_sec:.3f} s")
    print("-" * 70)
    print("步态周期详情（各相时长之和 = 周期时长）:")
    if left_cycles:
        print("  左侧周期:")
        for c in left_cycles:
            print(f"    周期 {c['cycle_id']}: 起止帧 {c['start_frame']}→{c['end_frame']}, 时长 {c['duration_sec']:.3f}s")
            for p in c['phases']:
                print(f"      {p['name']}: {p['duration_sec']:.3f}s")
    if right_cycles:
        print("  右侧周期:")
        for c in right_cycles:
            print(f"    周期 {c['cycle_id']}: 起止帧 {c['start_frame']}→{c['end_frame']}, 时长 {c['duration_sec']:.3f}s")
            for p in c['phases']:
                print(f"      {p['name']}: {p['duration_sec']:.3f}s")
    print("=" * 70)

    # 保存结果
    save_results(
        task_id=task_id,
        patient_info=patient_info,
        video_info=video_info,
        gait_cycle=gait_cycle,
        gait_events=gait_events,
        spatiotemporal=spatiotemporal,
        joint_angles=joint_angles,
        segment_angles=segment_angles,
        left_stride_mean=left_stride_mean,
        right_stride_mean=right_stride_mean,
        joint_angle_df=joint_angle_df,
        side_trc_valid_frames=side_trc_valid_frames,
        front_trc_valid_frames=front_trc_valid_frames,
        frontal_plane_estimates=frontal_estimates
    )

    send_status(task_id, "completed", 100, "completed", "Analysis complete")
    print("分析完成！")


# ===================== 程序入口 =====================
if __name__ == "__main__":
    # 检查必要配置文件
    if not os.path.exists("Config_side.toml"):
        print("错误: 未找到 Config_side.toml，程序退出")
        sys.exit(1)
    front_exists = os.path.exists("Config_front.toml")

    try:
        side_video_name = get_video_name_from_toml("Config_side.toml")
        front_video_name = get_video_name_from_toml("Config_front.toml") if front_exists else None
    except Exception as e:
        print(f"读取配置文件失败: {str(e)}")
        sys.exit(1)

    # 初始化任务ID和日志
    TASK_ID = datetime.now().strftime("%Y%m%d_%H%M%S")
    log_path = os.path.join(OUTPUT_DIR, "log.txt")
    logger = Logger(log_path)
    sys.stdout = logger
    sys.stderr = logger

    print("=" * 70)
    print("步态分析程序启动")
    print(f"时间: {datetime.now().strftime('%Y-%m-%d %H:%M:%S')}")
    print(f"任务ID: {TASK_ID}")
    print(f"当前目录下是否存在Config_front.toml: {front_exists}")
    print(f"结果保存目录: {OUTPUT_DIR}")
    print("=" * 80)

    # 构建Sports2D运行队列
    runs = []
    if front_exists:
        side_sports2d_dir = os.path.join(OUTPUT_DIR, f"{side_video_name}_Sports2D")
        front_sports2d_dir = os.path.join(OUTPUT_DIR, f"{front_video_name}_Sports2D")
        runs = [
            {
                "name": "侧面",
                "config": "Config_side.toml",
                "required_dirs": [side_sports2d_dir],
                "required_files": [
                    os.path.join(side_sports2d_dir, f"{side_video_name}_Sports2D_m_person00.trc")
                ],
                "progress_start": 10,
                "progress_end": 45,
                "stage": "pose_estimation_side",
                "stage_ok": "pose_estimation_side_ok",
                "msg_start": "Performing lateral human body keypoint recognition",
                "msg_ok": "Side view human keypoint recognition completed"
            },
            {
                "name": "正面",
                "config": "Config_front.toml",
                "required_dirs": [front_sports2d_dir],
                "required_files": [],
                "progress_start": 55,
                "progress_end": 70,
                "stage": "pose_estimation_front",
                "stage_ok": "pose_estimation_front_ok",
                "msg_start": "Performing front human body keypoint recognition",
                "msg_ok": "Frontal human keypoint recognition completed"
            }
        ]
    else:
        side_sports2d_dir = os.path.join(OUTPUT_DIR, f"{side_video_name}_Sports2D")
        runs = [
            {
                "name": "侧面",
                "config": "Config_side.toml",
                "required_dirs": [side_sports2d_dir],
                "required_files": [
                    os.path.join(side_sports2d_dir, f"{side_video_name}_Sports2D_m_person00.trc")
                ],
                "progress_start": 25,
                "progress_end": 50,
                "stage": "pose_estimation_side",
                "stage_ok": "pose_estimation_side_ok",
                "msg_start": "Performing lateral human body keypoint recognition",
                "msg_ok": "Side view human keypoint recognition completed"
            }
        ]

    # 运行Sports2D
    success = True
    for run in runs:
        if not run_sports2d_for_config(
                task_id=TASK_ID,
                config_name=run["name"],
                config_file=run["config"],
                required_dirs=run["required_dirs"],
                required_files=run["required_files"],
                progress_start=run["progress_start"],
                progress_end=run["progress_end"],
                stage_msg=run["stage"],
                stage_ok=run["stage_ok"],
                msg_start=run["msg_start"],
                msg_ok=run["msg_ok"]
        ):
            success = False
            break

    if not success:
        print("\n数据生成失败，程序退出")
        sys.exit(1)

    # 执行主分析
    print("\n开始步态分析...")
    try:
        main_analysis(TASK_ID, side_video_name, front_video_name if front_exists else None)
        print("\n程序执行完成！")
    except Exception as e:
        send_status(TASK_ID, "failed", 0, "error", "程序执行出错", str(e))
        print(f"\n程序出错: {str(e)}")
        import traceback
        traceback.print_exc()
    finally:
        # 清理资源
        import gc
        gc.collect()
        sys.stdout = logger.console
        sys.stderr = sys.__stderr__
        logger.close()
