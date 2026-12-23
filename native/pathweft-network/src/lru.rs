//! NET-75: a bounded id cache. Every entry remembers when it was last used
//! (seconds on the owner's monotonic clock). Entries idle longer than the
//! owner's age limit are dropped by `evict_idle`; over the count cap the least
//! recently used eighth is dropped at once, so a full cache does not scan on
//! every insert. Dropping only forgets a cached lookup: the owner rebuilds an
//! evicted entry from the store or the file the next time it is seen.

use std::borrow::Borrow;
use std::collections::HashMap;
use std::hash::Hash;

pub struct Lru<K, V> {
    map: HashMap<K, (V, u64)>,
    cap: usize,
    now: u64,
}

impl<K: Hash + Eq, V> Lru<K, V> {
    pub fn new(cap: usize) -> Lru<K, V> {
        Lru { map: HashMap::new(), cap: cap.max(1), now: 0 }
    }

    /// Sets the clock used to stamp entries touched from now on.
    pub fn set_now(&mut self, now: u64) {
        self.now = now;
    }

    pub fn len(&self) -> usize {
        self.map.len()
    }

    pub fn contains<Q: Hash + Eq + ?Sized>(&self, k: &Q) -> bool
    where
        K: Borrow<Q>,
    {
        self.map.contains_key(k)
    }

    /// The cached value, marked as used now.
    pub fn get<Q: Hash + Eq + ?Sized>(&mut self, k: &Q) -> Option<&V>
    where
        K: Borrow<Q>,
    {
        let now = self.now;
        self.map.get_mut(k).map(|e| {
            e.1 = now;
            &e.0
        })
    }

    pub fn insert(&mut self, k: K, v: V) {
        if !self.map.contains_key(&k) && self.map.len() >= self.cap {
            self.evict_oldest(self.cap.div_ceil(8));
        }
        self.map.insert(k, (v, self.now));
    }

    pub fn remove<Q: Hash + Eq + ?Sized>(&mut self, k: &Q)
    where
        K: Borrow<Q>,
    {
        self.map.remove(k);
    }

    pub fn clear(&mut self) {
        self.map = HashMap::new();
    }

    /// Drops entries not used for `max_idle` seconds; returns how many.
    pub fn evict_idle(&mut self, max_idle: u64) -> usize {
        let before = self.map.len();
        // Idle means `now - stamp >= max_idle`; an entry stamped 0 near startup is not idle yet (audit nit).
        let now = self.now;
        self.map.retain(|_, e| now.saturating_sub(e.1) < max_idle);
        self.shrink();
        before - self.map.len()
    }

    /// Drops the `n` least recently used entries.
    fn evict_oldest(&mut self, n: usize) {
        let mut stamps: Vec<u64> = self.map.values().map(|e| e.1).collect();
        if n >= stamps.len() {
            self.map.clear();
            return;
        }
        let (_, &mut nth, _) = stamps.select_nth_unstable(n - 1);
        // Entries stamped before the n-th oldest go first, then ties until n are gone.
        let mut ties = n - self.map.values().filter(|e| e.1 < nth).count();
        self.map.retain(|_, e| {
            if e.1 < nth {
                return false;
            }
            if e.1 == nth && ties > 0 {
                ties -= 1;
                return false;
            }
            true
        });
    }

    /// Gives memory back once the map holds under a quarter of its capacity.
    fn shrink(&mut self) {
        if self.map.capacity() > 64 && self.map.capacity() > self.map.len() * 4 {
            self.map.shrink_to(self.map.len() * 2);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn idle_entries_go_and_used_ones_stay() {
        let mut c: Lru<u32, u32> = Lru::new(100);
        c.set_now(0);
        c.insert(1, 10);
        c.insert(2, 20);
        c.set_now(50_000);
        assert_eq!(c.get(&1), Some(&10));
        c.set_now(86_400 + 10);
        assert_eq!(c.evict_idle(86_400), 1);
        assert!(c.contains(&1));
        assert!(!c.contains(&2));
    }

    #[test]
    fn entries_from_the_first_second_are_not_idle_after_ten_minutes() {
        let mut c: Lru<u32, u32> = Lru::new(100);
        c.set_now(0);
        c.insert(1, 10);
        c.set_now(600);
        assert_eq!(c.evict_idle(86_400), 0);
        assert!(c.contains(&1));
    }

    #[test]
    fn a_full_cache_drops_the_least_recently_used_first() {
        let mut c: Lru<u32, u32> = Lru::new(16);
        for i in 0..16 {
            c.set_now(i as u64);
            c.insert(i, i);
        }
        // Entry 0 is used again, so 1 and 2 are now the oldest.
        c.set_now(100);
        c.get(&0);
        c.set_now(101);
        c.insert(99, 99);
        assert_eq!(c.len(), 15);
        assert!(c.contains(&0) && c.contains(&99) && c.contains(&3));
        assert!(!c.contains(&1) && !c.contains(&2));
    }

    #[test]
    fn ties_drop_exactly_the_eighth() {
        let mut c: Lru<u32, u32> = Lru::new(16);
        for i in 0..16 {
            c.insert(i, i);
        }
        c.insert(100, 0);
        assert_eq!(c.len(), 15);
        assert!(c.contains(&100));
    }
}
