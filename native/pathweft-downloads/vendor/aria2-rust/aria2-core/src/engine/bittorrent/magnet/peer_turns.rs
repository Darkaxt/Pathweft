//! Whose turn it is among the peers that may have the description of a magnet.

use std::collections::HashMap;
use std::net::SocketAddr;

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
}
