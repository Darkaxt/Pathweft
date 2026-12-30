//! Whose turn it is among the peers that may have the description of a magnet.

use std::collections::HashMap;
use std::net::SocketAddr;
use std::time::{Duration, Instant};

/// So many peers are remembered; more only while one answer names more.
const REMEMBERED: usize = 1000;

struct Seen {
    asked: u64,
    named: u64,
}

/// When each peer was asked last, counted in answers of the sources.
#[derive(Default)]
pub(crate) struct PeerTurns {
    seen: HashMap<SocketAddr, Seen>,
    turn: u64,
}

impl PeerTurns {
    /// A source named these peers. Those that were not asked for the longest time come first, the new ones before all.
    pub(crate) fn sort(&mut self, peers: &mut [SocketAddr]) {
        self.turn += 1;
        for peer in peers.iter() {
            if let Some(seen) = self.seen.get_mut(peer) {
                seen.named = self.turn;
            }
        }
        peers.sort_by_key(|peer| self.seen.get(peer).map(|seen| seen.asked));
    }

    pub(crate) fn asked(&mut self, peers: impl IntoIterator<Item = SocketAddr>) {
        let turn = self.turn;
        let now = |peer| {
            (
                peer,
                Seen {
                    asked: turn,
                    named: turn,
                },
            )
        };
        self.seen.extend(peers.into_iter().map(now));
        if self.seen.len() > REMEMBERED {
            // Those that no source has named for the longest time are forgotten, never one of this answer.
            let mut named = self
                .seen
                .values()
                .map(|seen| seen.named)
                .collect::<Vec<_>>();
            named.sort_unstable_by(|a, b| b.cmp(a));
            let oldest = named[REMEMBERED];
            self.seen
                .retain(|_, seen| seen.named > oldest || seen.named == turn);
        }
    }
}

/// How long a peer that gave a wrong description is left alone: twice as long each time.
const FIRST_REST: Duration = Duration::from_secs(30);
const LONGEST_REST: Duration = Duration::from_secs(30 * 60);

/// The peers that alone gave a whole description, and a wrong one (#845).
#[derive(Default)]
pub(crate) struct WrongGivers {
    rests: HashMap<SocketAddr, (Duration, Instant)>,
}

impl WrongGivers {
    pub(crate) fn note(&mut self, peer: SocketAddr, now: Instant) {
        // Who did nothing wrong for that long starts anew.
        self.rests
            .retain(|_, (_, until)| now < *until + LONGEST_REST);
        let rest = self
            .rests
            .get(&peer)
            .map_or(FIRST_REST, |(rest, _)| (*rest * 2).min(LONGEST_REST));
        if self.rests.len() >= REMEMBERED
            && !self.rests.contains_key(&peer)
            && let Some(next) = self.rests.iter().min_by_key(|(_, (_, until))| *until)
        {
            let next = *next.0;
            self.rests.remove(&next);
        }
        self.rests.insert(peer, (rest, now + rest));
    }

    pub(crate) fn rests(&self, peer: SocketAddr, now: Instant) -> bool {
        self.rests.get(&peer).is_some_and(|(_, until)| now < *until)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn peers(start: u32, count: u32) -> Vec<SocketAddr> {
        (start..start + count)
            .map(|n| SocketAddr::from((n.to_be_bytes(), 6881)))
            .collect()
    }

    #[test]
    fn everyone_of_a_long_list_gets_a_turn_and_another() {
        for length in [51, REMEMBERED as u32 + 70] {
            let list = peers(1, length);
            let mut turns = PeerTurns::default();
            let rounds = length.div_ceil(20);
            for _ in 0..3 {
                let mut asked = std::collections::HashSet::new();
                for _ in 0..rounds {
                    let mut named = list.clone();
                    turns.sort(&mut named);
                    named.truncate(20);
                    asked.extend(named.iter().copied());
                    turns.asked(named);
                }
                assert_eq!(asked.len(), list.len());
            }
        }
    }

    #[test]
    fn the_history_stays_bounded() {
        let mut turns = PeerTurns::default();
        for round in 0..200 {
            let mut named = peers(1 + round * 20, 20);
            turns.sort(&mut named);
            turns.asked(named);
            assert!(turns.seen.len() <= REMEMBERED);
        }
        assert!(turns.seen.len() > REMEMBERED / 2);
    }

    #[test]
    fn who_gives_a_wrong_description_rests_longer_each_time() {
        let mut wrong = WrongGivers::default();
        let list = peers(1, REMEMBERED as u32 + 50);
        let (liar, other) = (list[0], list[1]);
        let mut now = Instant::now();
        let mut last = Duration::ZERO;
        for _ in 0..10 {
            assert!(!wrong.rests(liar, now));
            wrong.note(liar, now);
            assert!(wrong.rests(liar, now) && !wrong.rests(other, now));
            let rest = wrong.rests[&liar].0;
            assert!(rest > last || rest == LONGEST_REST);
            last = rest;
            now += rest;
        }
        assert_eq!(last, LONGEST_REST);
        wrong.note(liar, now + 2 * LONGEST_REST);
        assert_eq!(wrong.rests[&liar].0, FIRST_REST);

        list.iter().for_each(|peer| wrong.note(*peer, now));
        assert_eq!(wrong.rests.len(), REMEMBERED);
    }
}
