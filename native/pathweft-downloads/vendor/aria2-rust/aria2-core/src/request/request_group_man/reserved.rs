//! Reserved (waiting) download queue operations.
//!
//! Reserved groups are downloads that have been added but not yet activated.
//! They are stored in a `VecDeque` behind a `std::sync::RwLock` to preserve
//! FIFO insertion order for promotion. When an active slot frees up, the
//! engine pops the front of this queue to activate the next download.

use std::collections::VecDeque;
use std::sync::Arc;
use std::sync::atomic::{AtomicU64, Ordering};

use super::RequestGroup;
use crate::util::rwlock_ext::RwLockRecover;

/// Pathweft (#870): when a download last started and when it came back to the queue, both counted
/// by its manager; 0 is never. Downloads that stop for a lower limit end at different moments.
#[derive(Default)]
pub(crate) struct QueueTurns {
    started: AtomicU64,
    returned: AtomicU64,
}

impl QueueTurns {
    pub(super) fn started(&self, turn: u64) {
        self.started.store(turn, Ordering::Relaxed);
        self.returned.store(0, Ordering::Relaxed);
    }

    pub(super) fn returned(&self, turn: u64) {
        self.returned.store(turn, Ordering::Relaxed);
    }

    /// Its place in the queue was chosen by hand.
    fn placed(&self) {
        self.returned.store(0, Ordering::Relaxed);
    }

    /// 0 for one that never ran.
    pub(super) fn start(&self) -> u64 {
        self.started.load(Ordering::Relaxed)
    }

    /// Whether `self` has come back already, and ran at the same time as the one of that `start`, which came later.
    fn goes_before(&self, start: u64) -> bool {
        self.start() < start && self.returned.load(Ordering::Relaxed) > start
    }
}

/// Where one that was started at `start` comes back to the queue: at the front, behind those that were started before it and
/// have come back while it still ran.
pub(super) fn place_of_returning<'a>(
    mut queue: impl DoubleEndedIterator<Item = &'a Arc<std::sync::RwLock<RequestGroup>>> + ExactSizeIterator,
    start: u64,
) -> usize {
    queue
        .rposition(|other| other.recover().queue_turns.goes_before(start))
        .map_or(0, |last| last + 1)
}

/// The reserved (waiting) download queue.
///
/// Uses `VecDeque` for O(1) front removal during promotion.
/// The `RwLock` allows concurrent reads from RPC status queries
/// while the engine loop has write access for promotion.
pub struct ReservedQueue {
    groups: std::sync::RwLock<VecDeque<Arc<std::sync::RwLock<RequestGroup>>>>,
}

impl ReservedQueue {
    /// Create an empty reserved queue.
    pub fn new() -> Self {
        Self {
            groups: std::sync::RwLock::new(VecDeque::new()),
        }
    }

    /// Add a group to the back of the reserved queue.
    pub fn push_back(&self, group: Arc<std::sync::RwLock<RequestGroup>>) {
        self.groups.recover_mut().push_back(group);
    }

    /// Puts one that ran back in its place.
    pub(super) fn insert_returned(&self, group: Arc<std::sync::RwLock<RequestGroup>>) {
        let mut groups = self.groups.recover_mut();
        let start = group.recover().queue_turns.start();
        let at = place_of_returning(groups.iter(), start);
        groups.insert(at, group);
    }

    /// Add a group to the front of the reserved queue.
    pub fn push_front(&self, group: Arc<std::sync::RwLock<RequestGroup>>) {
        self.groups.recover_mut().push_front(group);
    }

    /// Insert a batch of groups at the front of the reserved queue.
    ///
    /// Mirrors C++ `RequestGroupMan::insertReservedGroup(0, nextGroups)`:
    /// child groups from `postDownloadProcessing()` are inserted at position 0
    /// so they are promoted before other waiting downloads.
    ///
    /// Groups are inserted in order: the first element of `groups` will be
    /// at the front of the queue (promoted first).
    pub fn insert_front_batch(&self, groups: Vec<Arc<std::sync::RwLock<RequestGroup>>>) {
        let mut queue = self.groups.recover_mut();
        for group in groups.into_iter().rev() {
            queue.push_front(group);
        }
    }

    /// Append multiple groups while holding the queue lock once.
    #[cfg(all(feature = "metalink", feature = "bittorrent"))]
    pub fn push_back_batch(
        &self,
        groups: impl IntoIterator<Item = Arc<std::sync::RwLock<RequestGroup>>>,
    ) {
        let mut queue = self.groups.recover_mut();
        queue.extend(groups);
    }

    /// Pop the front group from the reserved queue.
    /// Returns `None` if the queue is empty.
    pub fn pop_front(&self) -> Option<Arc<std::sync::RwLock<RequestGroup>>> {
        self.groups.recover_mut().pop_front()
    }

    /// Remove and return every group still waiting in the queue.
    ///
    /// Force shutdown uses this to discard work that has not acquired an
    /// engine slot yet. Active groups remain owned by the engine so their
    /// running commands can observe the force-halt request and finalize.
    pub fn drain(&self) -> Vec<Arc<std::sync::RwLock<RequestGroup>>> {
        self.groups.recover_mut().drain(..).collect()
    }

    /// Number of groups in the reserved queue.
    pub fn len(&self) -> usize {
        self.groups.recover().len()
    }

    /// Whether the reserved queue is empty.
    pub fn is_empty(&self) -> bool {
        self.groups.recover().is_empty()
    }

    /// Find a reserved group by GID.
    pub fn find_by_gid(
        &self,
        gid: crate::request::request_group::GroupId,
    ) -> Option<Arc<std::sync::RwLock<RequestGroup>>> {
        self.groups
            .recover()
            .iter()
            .find(|g| g.recover().gid() == gid)
            .cloned()
    }

    /// Find a reserved group by hex GID string.
    /// Used by RPC `tellWaiting` / `changePosition`.
    #[allow(dead_code)]
    pub fn find_by_hex(&self, hex: &str) -> Option<Arc<std::sync::RwLock<RequestGroup>>> {
        let gid = crate::request::request_group::GroupId::from_hex_string(hex)?;
        self.find_by_gid(gid)
    }

    /// Remove a group from the reserved queue by GID.
    pub fn remove_by_gid(
        &self,
        gid: crate::request::request_group::GroupId,
    ) -> Option<Arc<std::sync::RwLock<RequestGroup>>> {
        let mut groups = self.groups.recover_mut();
        let pos = groups.iter().position(|g| g.recover().gid() == gid)?;
        groups.remove(pos)
    }

    /// Iterate over all reserved groups (read-only snapshot).
    pub fn iter_snapshot(&self) -> Vec<Arc<std::sync::RwLock<RequestGroup>>> {
        self.groups.recover().iter().cloned().collect()
    }

    /// Change the position of a group in the reserved queue.
    /// Mirrors C++ `RequestGroupMan::changeReservedGroupPosition`.
    #[allow(dead_code)]
    pub fn change_position(
        &self,
        gid: crate::request::request_group::GroupId,
        pos: i32,
        how: PositionMode,
    ) -> Option<usize> {
        let mut groups = self.groups.recover_mut();
        let current = groups.iter().position(|g| g.recover().gid() == gid)?;

        let last = groups.len().saturating_sub(1) as i64;
        let current = current as i64;
        let new_pos = match how {
            PositionMode::SetFromStart => pos as i64,
            PositionMode::MoveFromStart => current.saturating_add(pos as i64),
            PositionMode::SetFromEnd => last.saturating_sub(pos as i64),
            PositionMode::MoveFromEnd => current.saturating_sub(pos as i64),
        }
        .clamp(0, last) as usize;

        let item = groups.remove(current as usize)?;
        item.recover().queue_turns.placed();
        groups.insert(new_pos, item);
        Some(new_pos)
    }

    /// Moves several groups as one, in the order they have in the queue. One that is no longer
    /// here is left out; tells how many were. A step from where they are keeps those at the end
    /// already in their places, and none of the others passes them.
    pub fn move_together(
        &self,
        gids: &[crate::request::request_group::GroupId],
        pos: i32,
        how: PositionMode,
    ) -> usize {
        let mut groups = self.groups.recover_mut();
        let mut named: Vec<bool> = groups
            .iter()
            .map(|g| {
                let g = g.recover();
                let named = gids.contains(&g.gid());
                if named {
                    g.queue_turns.placed();
                }
                named
            })
            .collect();
        let count = named.iter().filter(|n| **n).count();
        let len = groups.len();
        let step = match how {
            PositionMode::SetFromStart | PositionMode::SetFromEnd => {
                let (picked, mut rest): (Vec<_>, Vec<_>) =
                    groups.drain(..).zip(named).partition(|(_, n)| *n);
                let pos = usize::try_from(pos).unwrap_or(0).min(rest.len());
                let at = if how == PositionMode::SetFromStart {
                    pos
                } else {
                    rest.len() - pos
                };
                rest.splice(at..at, picked);
                groups.extend(rest.into_iter().map(|(g, _)| g));
                return count;
            }
            PositionMode::MoveFromStart => i64::from(pos),
            PositionMode::MoveFromEnd => -i64::from(pos),
        };
        for _ in 0..step.unsigned_abs().min(len as u64) {
            let mut stuck = 0;
            for n in 0..len {
                // Towards the end the same is done from the other side.
                let at = if step < 0 { n } else { len - 1 - n };
                if !named[at] {
                    continue;
                }
                if n == stuck {
                    stuck += 1;
                    continue;
                }
                let to = if step < 0 { at - 1 } else { at + 1 };
                groups.swap(at, to);
                named.swap(at, to);
            }
        }
        count
    }
}

/// Position mode for `change_position`, matching C++ `OffsetMode`.
#[allow(dead_code)]
#[derive(Debug, Clone, Copy, PartialEq)]
pub enum PositionMode {
    /// Set position from the start of the queue.
    SetFromStart,
    /// Move position relative to current, from the start.
    MoveFromStart,
    /// Set position from the end of the queue.
    SetFromEnd,
    /// Move position relative to current, from the end.
    MoveFromEnd,
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::request::request_group::{DownloadOptions, GroupId};

    fn make_group(id: u64) -> Arc<std::sync::RwLock<RequestGroup>> {
        Arc::new(std::sync::RwLock::new(RequestGroup::new(
            GroupId(id),
            vec![format!("http://example.com/file{}.bin", id)],
            DownloadOptions::default(),
        )))
    }

    #[test]
    fn test_push_pop_fifo() {
        let q = ReservedQueue::new();
        let g1 = make_group(1);
        let g2 = make_group(2);
        q.push_back(g1);
        q.push_back(g2);
        assert_eq!(q.len(), 2);
        let first = q.pop_front().unwrap();
        assert_eq!(first.recover().gid(), GroupId(1));
        assert_eq!(q.len(), 1);
    }

    #[test]
    fn test_find_by_gid() {
        let q = ReservedQueue::new();
        q.push_back(make_group(10));
        q.push_back(make_group(20));
        let found = q.find_by_gid(GroupId(20));
        assert!(found.is_some());
        assert_eq!(found.unwrap().recover().gid(), GroupId(20));
        assert!(q.find_by_gid(GroupId(99)).is_none());
    }

    #[test]
    fn test_remove_by_gid() {
        let q = ReservedQueue::new();
        q.push_back(make_group(1));
        q.push_back(make_group(2));
        q.push_back(make_group(3));
        let removed = q.remove_by_gid(GroupId(2));
        assert!(removed.is_some());
        assert_eq!(q.len(), 2);
        assert!(q.find_by_gid(GroupId(2)).is_none());
    }

    #[test]
    fn several_move_as_one_and_keep_their_order() {
        let moved = |queue: &[u64], gids: &[u64], pos, how| {
            let q = ReservedQueue::new();
            queue.iter().for_each(|id| q.push_back(make_group(*id)));
            let gids: Vec<_> = gids.iter().map(|id| GroupId(*id)).collect();
            let count = q.move_together(&gids, pos, how);
            let now: Vec<u64> = q
                .iter_snapshot()
                .iter()
                .map(|g| g.recover().gid().0)
                .collect();
            (count, now)
        };
        use PositionMode::*;
        assert_eq!(
            moved(&[1, 2, 3, 4], &[3, 2], 0, SetFromStart),
            (2, vec![2, 3, 1, 4])
        );
        assert_eq!(
            moved(&[1, 2, 3, 4], &[3, 1], 0, SetFromEnd),
            (2, vec![2, 4, 1, 3])
        );
        // One started meanwhile and is no longer in the queue: the others go one place.
        assert_eq!(
            moved(&[2, 3, 4], &[1, 2, 3], 1, MoveFromStart),
            (2, vec![4, 2, 3])
        );
        assert_eq!(
            moved(&[1, 2, 3, 4], &[2, 4], -1, MoveFromStart),
            (2, vec![2, 1, 4, 3])
        );
        // At the end already: nobody is passed.
        assert_eq!(
            moved(&[1, 2, 3], &[2, 3], 1, MoveFromStart),
            (2, vec![1, 2, 3])
        );
        assert_eq!(
            moved(&[1, 2, 3], &[1, 2], -1, MoveFromStart),
            (2, vec![1, 2, 3])
        );
        assert_eq!(
            moved(&[1, 2, 3, 4], &[1, 4], 1, MoveFromStart),
            (2, vec![2, 1, 3, 4])
        );
        assert_eq!(moved(&[1, 2], &[9], 1, MoveFromStart), (0, vec![1, 2]));
        assert_eq!(moved(&[], &[9], 0, SetFromEnd), (0, vec![]));
    }
}
