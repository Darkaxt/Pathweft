//! BitTorrent v2 Merkle tree primitives (BEP 52).

use sha2::{Digest, Sha256};

pub const BLOCK_SIZE: usize = 16 * 1024;

pub fn hash_block(block: &[u8]) -> [u8; 32] {
    Sha256::digest(block).into()
}

pub fn parent_hash(left: &[u8; 32], right: &[u8; 32]) -> [u8; 32] {
    let mut input = [0u8; 64];
    input[..32].copy_from_slice(left);
    input[32..].copy_from_slice(right);
    Sha256::digest(input).into()
}

/// Compute a BEP 52 file root from complete file bytes.
pub fn file_root(data: &[u8]) -> [u8; 32] {
    if data.is_empty() {
        return [0u8; 32];
    }
    let mut leaves: Vec<[u8; 32]> = data.chunks(BLOCK_SIZE).map(hash_block).collect();
    let leaf_count = leaves.len().next_power_of_two();
    leaves.resize(leaf_count, [0u8; 32]);
    reduce_tree(leaves)
}

/// Compute the root from a piece layer. The layer must contain complete 16 KiB
/// block-subtree roots. BEP 52 pads the leaves with zeros, so a missing piece
/// is the root of a whole subtree of them.
pub fn root_from_piece_layer(piece_layer: &[[u8; 32]], piece_length: usize) -> Option<[u8; 32]> {
    if piece_layer.is_empty() {
        return None;
    }
    let target_len = piece_layer.len().next_power_of_two();
    let mut hashes = piece_layer.to_vec();
    hashes.resize(target_len, piece_root(&[], piece_length)?);
    Some(reduce_tree(hashes))
}

pub fn verify_piece_layer(root: &[u8; 32], piece_layer: &[[u8; 32]], piece_length: usize) -> bool {
    root_from_piece_layer(piece_layer, piece_length).is_some_and(|actual| &actual == root)
}

/// Compute the BEP 52 subtree root for one torrent piece. Missing blocks in
/// the final piece are represented by the empty-block hash.
pub fn piece_root(data: &[u8], piece_length: usize) -> Option<[u8; 32]> {
    if piece_length < BLOCK_SIZE || !piece_length.is_multiple_of(BLOCK_SIZE) {
        return None;
    }
    if data.len() > piece_length {
        return None;
    }
    let block_count = piece_length / BLOCK_SIZE;
    if !block_count.is_power_of_two() {
        return None;
    }
    let mut leaves: Vec<_> = data.chunks(BLOCK_SIZE).map(hash_block).collect();
    leaves.resize(block_count, [0u8; 32]);
    Some(reduce_tree(leaves))
}

fn reduce_tree(mut hashes: Vec<[u8; 32]>) -> [u8; 32] {
    while hashes.len() > 1 {
        hashes = hashes
            .as_chunks::<2>()
            .0
            .iter()
            .map(|pair| parent_hash(&pair[0], &pair[1]))
            .collect();
    }
    hashes[0]
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn empty_file_has_stable_root() {
        assert_eq!(file_root(&[]), [0u8; 32]);
    }

    #[test]
    fn file_root_changes_when_data_changes() {
        assert_ne!(file_root(b"a"), file_root(b"b"));
    }

    #[test]
    fn piece_layer_verification_rejects_tampering() {
        let layer = [hash_block(b"piece-a"), hash_block(b"piece-b")];
        let root = root_from_piece_layer(&layer, BLOCK_SIZE).unwrap();
        assert!(verify_piece_layer(&root, &layer, BLOCK_SIZE));

        let mut changed = layer;
        changed[1] = hash_block(b"corrupted");
        assert!(!verify_piece_layer(&root, &changed, BLOCK_SIZE));
    }

    /// #829: three pieces of 32 KiB. The hashes are those of the reference creator in BEP 52.
    #[test]
    fn a_missing_piece_is_padded_as_a_whole_piece() {
        const PIECE: usize = 2 * BLOCK_SIZE;
        let known = |hash: &str| <[u8; 32]>::try_from(hex::decode(hash).unwrap()).unwrap();
        let layer = [
            known("8c3f0c61634e7cc1e4f99982ddb1f9e45f89c0c4077ebc635e7c661755d69aee"),
            known("9df824f06ad2c1ee718f17b716e1e59feaa88f163a1a9b53908495b0f0338361"),
            known("e799cf798f59d80e136adcca596ec210aa5f8f4ec46c7d5b1015ab75943aa83f"),
        ];
        let root = known("fe7f0f7e2c061bc464e7498454b12da9a64c6b969ed7b0965c3b7efad369cfce");
        assert!(verify_piece_layer(&root, &layer, PIECE));
        assert!(!verify_piece_layer(&root, &layer[..2], PIECE));

        let data = (0..2 * PIECE + 100)
            .map(|n| (n * 31 + n / BLOCK_SIZE) as u8)
            .collect::<Vec<_>>();
        let pieces = data
            .chunks(PIECE)
            .map(|piece| piece_root(piece, PIECE).unwrap());
        assert_eq!(pieces.collect::<Vec<_>>(), layer);
        assert_eq!(file_root(&data), root);
    }

    #[test]
    fn piece_root_rejects_corruption_and_pads_final_piece() {
        let data = vec![7u8; BLOCK_SIZE + 3];
        let root = piece_root(&data, BLOCK_SIZE * 2).unwrap();
        assert_eq!(root, piece_root(&data, BLOCK_SIZE * 2).unwrap());
        assert_ne!(
            root,
            piece_root(&[8u8; BLOCK_SIZE + 3], BLOCK_SIZE * 2).unwrap()
        );
        assert!(piece_root(&vec![0u8; BLOCK_SIZE * 2 + 1], BLOCK_SIZE * 2).is_none());
    }
}
