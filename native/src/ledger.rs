//! Allocation of observed weekly changes. Timestamps are UTC .NET ticks.
//! Input and output buffers are owned by the caller and never retained.
use std::slice;
const HALF_HOUR: i64 = 30 * 60 * 10_000_000;

#[repr(C)]
#[derive(Clone, Copy)]
struct Balance {
    at: i64,
    reset: i64,
    remaining: i32,
    account: i32,
}
#[repr(C)]
struct Call {
    at: i64,
    weight: f64,
}
#[repr(C)]
#[derive(Default, Copy, Clone)]
struct Share {
    from: i64,
    to: i64,
    points: f64,
}

fn attribute(calls: &[Call], history: &mut [Balance], shares: &mut [Share]) {
    history.sort_by_key(|b| b.at);
    let mut n = 0;
    for i in 0..history.len() {
        if n == 0 || history[i].at != history[n - 1].at {
            n += 1
        }
        history[n - 1] = history[i];
    }
    // Stable ties match the response order used by the UI, including revisions.
    let mut ids: Vec<_> = (0..calls.len())
        .filter(|&i| calls[i].weight >= 0.)
        .collect();
    ids.sort_by_key(|&i| calls[i].at);
    let mut last: Option<Balance> = None;
    let mut previous: Option<Balance> = None;
    let mut anchor = None;
    let mut cursor = 0;
    shares.fill(Share::default());
    for i in 0..n {
        let mut p = history[i];
        if let (Some(before), Some(next)) = (last, history[..n].get(i + 1)) {
            if before.account == p.account
                && next.account == p.account
                && next.remaining <= before.remaining
                && next.reset.abs_diff(p.reset) <= HALF_HOUR as u64
                && p.remaining < 100
                && p.remaining > before.remaining
                && p.reset > p.at
                && before.reset > before.at
                && p.reset.abs_diff(before.reset) <= HALF_HOUR as u64
            {
                p.remaining = before.remaining;
            }
        }
        last = Some(p);
        if p.account == 0 {
            continue;
        }
        let continuous = previous.is_some_and(|b| {
            b.account == p.account
                && p.reset > p.at
                && p.remaining <= b.remaining
                && p.reset.abs_diff(b.reset) <= HALF_HOUR as u64
        });
        previous = Some(p);
        if !continuous {
            anchor = Some(p);
            continue;
        }
        let Some(start) = anchor else { continue };
        if start.remaining == p.remaining {
            continue;
        }
        while cursor < ids.len() && calls[ids[cursor]].at <= start.at {
            cursor += 1
        }
        let first = cursor;
        let mut total = 0.;
        let mut valid = true;
        while cursor < ids.len() && calls[ids[cursor]].at <= p.at {
            let w = calls[ids[cursor]].weight;
            total += w;
            valid &= w > 0.;
            cursor += 1;
        }
        if valid && total > 0. {
            let drop = f64::from(start.remaining) - f64::from(p.remaining);
            for &j in &ids[first..cursor] {
                shares[j] = Share {
                    from: start.at,
                    to: p.at,
                    points: drop * calls[j].weight / total,
                };
            }
        }
        anchor = Some(p);
    }
}

// SAFETY: both exports require disjoint buffers of the specified lengths.
// The managed bridge passes only initialized records and frees them in finally.
#[no_mangle]
unsafe extern "C" fn quota_attribute(
    calls: *const Call,
    n: usize,
    history: *mut Balance,
    m: usize,
    shares: *mut Share,
) -> i32 {
    if calls.is_null() || history.is_null() || shares.is_null() {
        return 0;
    }
    std::panic::catch_unwind(|| {
        attribute(
            slice::from_raw_parts(calls, n),
            slice::from_raw_parts_mut(history, m),
            slice::from_raw_parts_mut(shares, n),
        )
    })
    .is_ok() as i32
}

#[repr(C)]
struct Timestamp {
    ticks: i64,
    index: i32,
    visible: i32,
}
#[no_mangle]
unsafe extern "C" fn quota_order(rows: *mut Timestamp, n: usize) -> i32 {
    if rows.is_null() {
        return 0;
    }
    std::panic::catch_unwind(|| {
        let rows = slice::from_raw_parts_mut(rows, n);
        rows.sort_unstable_by_key(|t| {
            (
                std::cmp::Reverse(t.visible),
                std::cmp::Reverse(t.ticks),
                t.index,
            )
        });
    })
    .is_ok() as i32
}

#[cfg(test)]
mod tests {
    use super::*;
    fn point(at: i64, remaining: i32) -> Balance {
        Balance {
            at,
            remaining,
            reset: 500,
            account: 1,
        }
    }
    #[test]
    fn timestamps_rebound_and_bounds() {
        let mut history = [point(10, 75), point(30, 71), point(20, 76), point(30, 72)];
        let calls = [
            Call { at: 30, weight: 2. },
            Call { at: 20, weight: 1. },
            Call { at: 10, weight: 1. },
            Call {
                at: 15,
                weight: -1.,
            },
        ];
        let mut shares = [Share::default(); 4];
        attribute(&calls, &mut history, &mut shares);
        assert_eq!(shares.map(|s| s.points), [2., 1., 0., 0.]);
        assert_eq!((shares[1].from, shares[1].to), (10, 30));
    }
    #[test]
    fn unknown_rate_or_different_account() {
        let mut history = [
            point(10, 90),
            point(20, 88),
            Balance {
                account: 2,
                ..point(30, 86)
            },
        ];
        let calls = [
            Call { at: 11, weight: 0. },
            Call { at: 12, weight: 2. },
            Call { at: 21, weight: 3. },
        ];
        let mut shares = [Share::default(); 3];
        attribute(&calls, &mut history, &mut shares);
        assert!(shares.iter().all(|s| s.points == 0.));
    }
}
