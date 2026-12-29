use sha1::Digest;

use crate::error::Result;

/// Verify a downloaded piece without running the digest on a Tokio worker.
///
/// The owned payload is returned so callers can write it after verification
/// without allocating a second piece-sized buffer.
pub(super) async fn verify_piece_hash_async(
    expected: Option<crate::engine::bittorrent::piece::PieceVerification>,
    data: Vec<u8>,
) -> Result<(bool, Vec<u8>)> {
    let Some(expected) = expected else {
        return Ok((false, data));
    };
    crate::checksum::hash_worker_pool::shared()
        .run(
            move || {
                Ok({
                    let verified = match expected {
                        crate::engine::bittorrent::piece::PieceVerification::Sha1(hashes) => hashes
                            .first()
                            .is_some_and(|hash| sha1::Sha1::digest(&data).as_slice() == hash),
                        crate::engine::bittorrent::piece::PieceVerification::V2 {
                            piece_length,
                            hashes,
                            single_piece_files,
                        } => hashes.first().and_then(Option::as_ref).is_some_and(|expected| {
                            let is_single = single_piece_files.first().copied().unwrap_or(false);
                            crate::engine::bittorrent::piece::manager::verify_v2_piece_bytes(
                                &data,
                                piece_length,
                                is_single,
                                expected,
                            )
                        }),
                        crate::engine::bittorrent::piece::PieceVerification::Hybrid {
                            piece_length,
                            sha1,
                            v2_hashes,
                            v2_content_lengths,
                            v2_single_piece_files,
                        } => {
                            let sha1_ok = sha1
                                .first()
                                .is_some_and(|hash| sha1::Sha1::digest(&data).as_slice() == hash);
                            let v2_ok = match v2_hashes.first().and_then(Option::as_ref) {
                                Some(expected) => v2_content_lengths
                                    .first()
                                    .copied()
                                    .filter(|length| *length != 0)
                                    .and_then(|length| data.get(..length as usize))
                                    .is_some_and(|content| {
                                        let is_single = v2_single_piece_files
                                            .first()
                                            .copied()
                                            .unwrap_or(false);
                                        crate::engine::bittorrent::piece::manager::verify_v2_piece_bytes(
                                            content,
                                            piece_length,
                                            is_single,
                                            expected,
                                        )
                                    }),
                                None => true,
                            };
                            sha1_ok && v2_ok
                        }
                    };
                    (verified, data)
                })
            },
            "piece hash",
        )
        .await
}
