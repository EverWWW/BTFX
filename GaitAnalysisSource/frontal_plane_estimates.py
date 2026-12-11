import csv

import numpy as np


SIDES = {"left": "L", "right": "R"}


def _result(status, cycles=0, reason=None):
    return {"status": status, "valid_cycles": cycles, "reason": reason}


def _empty(reason):
    return {
        "method": "frontal_2d_v2",
        "phase": "stance",
        **{metric: {side: _result("indeterminate", reason=reason) for side in SIDES}
           for metric in ("hip", "ankle")},
    }


def _read_trc(path, *, include_points):
    with open(path, newline="", encoding="utf-8-sig", errors="replace") as stream:
        rows = csv.reader(stream, delimiter="\t")
        next(rows)
        next(rows)
        rate = float(next(rows)[0])
        columns = next(rows)
        next(rows)
        frames = [row for row in rows if row and row[0].strip()]
    times = np.asarray([float(row[1]) for row in frames])
    if not include_points:
        return rate, times, None
    points = {}
    for side in SIDES.values():
        for marker in ("Hip", "Knee", "Ankle", "Heel", "BigToe", "SmallToe"):
            name = side + marker
            if name in columns:
                i = columns.index(name)
                points[name] = np.asarray([
                    [float(row[j]) if j < len(row) and row[j].strip() else np.nan for j in (i, i + 1)]
                    for row in frames
                ]).reshape(-1, 2)
            else:
                points[name] = np.full((len(frames), 2), np.nan)
    return rate, times, points


def _length(vector):
    return np.linalg.norm(vector, axis=1)


def _projection(vector, axis):
    return np.sum(vector * axis, axis=1)


def _angles(points, side):
    opposite = "R" if side == "L" else "L"
    hip, knee, ankle, heel, medial, lateral = (
        points[side + name] for name in ("Hip", "Knee", "Ankle", "Heel", "BigToe", "SmallToe")
    )
    inward = points[opposite + "Hip"] - hip
    hip_width = _length(inward)
    with np.errstate(invalid="ignore", divide="ignore"):
        inward = inward / hip_width[:, None]
        down = inward[:, ::-1] * [-1, 1]
        down = np.where(down[:, 1:] < 0, -down, down)
        thigh = knee - hip
        thigh_down = _projection(thigh, down)
        hip_angle = np.degrees(np.arctan2(_projection(thigh, inward), thigh_down))
        hip_angle[(hip_width < 12) | (thigh_down < 12) | (down[:, 1] < 0.8)] = np.nan

        shank = ankle - knee
        shank_down = shank / _length(shank)[:, None]
        shank_inward = shank_down[:, ::-1] * [1, -1]
        shank_inward = np.where(_projection(shank_inward, inward)[:, None] < 0,
                                -shank_inward, shank_inward)
        toe_width = lateral - medial
        rearfoot = heel - ankle
        width = _projection(toe_width, -shank_inward)
        heel_depth = _projection(rearfoot, shank_down)
        toe_tilt = np.degrees(np.arctan2(_projection(toe_width, shank_down), width))
        heel_tilt = np.degrees(np.arctan2(_projection(rearfoot, shank_inward), heel_depth))
        foot_ok = np.isfinite(hip_angle) & (shank[:, 1] > 12) & (width >= 6) & (heel_depth >= 4)
        agreed = np.where(np.sign(toe_tilt) == np.sign(heel_tilt),
                          np.sign(toe_tilt) * np.minimum(abs(toe_tilt), abs(heel_tilt)), 0)
    return hip_angle, np.where(foot_ok, agreed, np.nan)


def _stance_windows(times, strikes, toe_offs):
    for start, next_start in zip(strikes, strikes[1:]):
        ends = [end for end in toe_offs if start < end < next_start]
        if len(ends) == 1 and 0 <= start < ends[0] < len(times):
            yield times[start], times[ends[0]]


def _votes(angles, timestamps, windows, rate, deadband):
    votes = []
    for start, end in windows:
        valid = angles[(timestamps >= start) & (timestamps <= end) & np.isfinite(angles)]
        if len(valid) < max(8, round((end - start) * rate) * 0.7):
            continue
        if np.mean(valid >= deadband) >= 0.7:
            votes.append(1)
        elif np.mean(valid <= -deadband) >= 0.7:
            votes.append(-1)
        else:
            votes.append(0)
    return votes


def _valid_timeline(times):
    return len(times) >= 2 and np.all(np.isfinite(times)) and np.all(np.diff(times) > 0)


def estimate_frontal_plane(front_path, side_path, side_rate, events, *, event_times):
    try:
        front_rate, front_times, points = _read_trc(front_path, include_points=True)
        side_px_rate, side_times, _ = _read_trc(side_path, include_points=False)
    except (OSError, ValueError, IndexError, StopIteration):
        return _empty("front_data_unavailable")

    # The timelines must describe the common start of synchronized recordings.
    # First valid pose timestamps cannot establish inter-camera synchronization.
    if (not all(_valid_timeline(times) for times in (front_times, side_times, event_times))
            or not np.isfinite(front_rate) or not np.isfinite(side_rate) or not np.isfinite(side_px_rate)
            or front_rate <= 0 or side_rate <= 0 or abs(front_rate - side_rate) > 0.1
            or abs(side_px_rate - side_rate) > 0.1
            or abs(front_times[0] - side_times[0]) > 2 / side_rate
            or abs(front_times[-1] - side_times[-1]) > 2 / side_rate
            or event_times[0] < side_times[0] - 2 / side_rate
            or event_times[-1] > side_times[-1] + 2 / side_rate):
        return _empty("timelines_not_aligned")

    result = _empty("insufficient_cycles")
    for side, prefix in SIDES.items():
        windows = list(_stance_windows(event_times, events[f"{side}_heel_strike_frames"],
                                       events[f"{side}_toe_off_frames"]))
        hip, foot = _angles(points, prefix)
        hip_votes = _votes(hip, front_times, windows, front_rate, 5)
        foot_votes = _votes(foot, front_times, windows, front_rate, 8)
        if hip_votes:
            status = "no_consistent_tendency"
            if all(vote == 1 for vote in hip_votes):
                status = "adduction_tendency" if len(hip_votes) >= 2 else "adduction_observed"
            elif all(vote == -1 for vote in hip_votes):
                status = "abduction_tendency" if len(hip_votes) >= 2 else "abduction_observed"
            elif any(hip_votes):
                status = "variable_tendency"
            result["hip"][side] = _result(status, len(hip_votes))

        # Report agreement between the two image cues without assigning
        # anatomical inversion/eversion from the projected landmarks.
        if not foot_votes:
            result["ankle"][side] = _result("indeterminate", reason="insufficient_foot_data")
        elif 1 in foot_votes and -1 in foot_votes:
            result["ankle"][side] = _result("variable_projected_tilt", len(foot_votes))
        elif any(foot_votes):
            result["ankle"][side] = _result("projected_tilt_observed", len(foot_votes))
        else:
            result["ankle"][side] = _result("no_sustained_projected_tilt", len(foot_votes))
    return result
