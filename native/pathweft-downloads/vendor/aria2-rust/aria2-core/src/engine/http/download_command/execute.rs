use std::sync::Arc;
use tracing::{debug, info, warn};

use crate::constants;
use crate::engine::active_output_registry::{OutputPathPolicy, global_registry};
use crate::engine::http::concurrent_download::{ConcurrentDownloadResult, ConcurrentDownloader};
use crate::engine::http::segment_downloader::HttpSegmentDownloader;
use crate::engine::http::sequential_download::SequentialDownloader;
use crate::engine::retry_policy::RetryPolicy;
use crate::engine::work_runner::run_single_work_item;
use crate::error::{Aria2Error, RecoverableError, Result};
use crate::filesystem::file_allocation;
use crate::filesystem::file_allocation_man;
use crate::filesystem::resume_helper::ResumeHelper;
use crate::http::response_processor::determine_filename_from_response;
use crate::util::rwlock_ext::RwLockRecover;

use super::DownloadCommand;
use super::range_probe_work::HttpRangeProbeWork;

impl DownloadCommand {
    pub(super) async fn execute_attempt(&mut self, uri: &str) -> Result<()> {
        debug!(
            "Starting download: {} -> {}",
            uri,
            self.output_path.display()
        );

        // Re-check cancellation before the metadata probe and filesystem work
        // so a remove issued before execution is honoured immediately.
        self.check_cancelled()?;
        // Pathweft HOST-17: without its key nothing is asked and nothing is written.
        let cipher = crate::util::pathweft_crypt::of(&self.group)?;
        let encrypted = cipher.is_some();
        // The size of such a file came with its address, so the file is asked for at once: no HEAD, and the first part shows whether the
        // server gives ranges. Without a name the one answer for the whole file names it.
        let sized = cipher.and_then(|cipher| cipher.size());

        if is_hls_playlist_uri(uri) {
            let result = self.execute_hls_playlist(uri).await;
            return self.finalize_attempt(result).await;
        }

        let options = self.group.recover().options_arc();
        self.publish_output_path();
        let known_total_length = self.group.recover().total_length();
        let needs_metadata_probe =
            options.uses_memory_download() && !options.uses_memory_download_for_uri(uri);
        let should_head = options.dry_run
            || (options.use_head && known_total_length == 0 && sized.is_none())
            || needs_metadata_probe;
        let head_resp = if should_head {
            let resp = self.send_head_with_redirects(uri).await;
            self.check_cancelled()?;
            resp
        } else {
            None
        };
        let mut prepared_get = if !should_head
            && !options.uses_memory_download()
            && !self.output_name_explicit
            && !self.output_path_resolved
        {
            let resp = self.send_get_with_redirects(uri).await;
            self.check_cancelled()?;
            resp
        } else {
            None
        };
        if (!options.use_head || sized.is_some())
            && let Some(prepared) = prepared_get.as_ref()
            && !prepared.response.status().is_success()
        {
            crate::util::pathweft_crypt::note_limit(&prepared.response, encrypted);
            let status = prepared.response.status();
            let status_code = status.as_u16();
            let error = if status_code == 401 || status_code == 407 {
                Aria2Error::Recoverable(RecoverableError::HttpAuthFailed {
                    message: format!("Authentication failed: HTTP {status_code}"),
                })
            } else if crate::http::response::is_redirect_status(status_code) {
                let location = prepared
                    .response
                    .headers()
                    .get(reqwest::header::LOCATION)
                    .and_then(|v| v.to_str().ok());
                match location {
                    None => Aria2Error::Recoverable(RecoverableError::HttpProtocolError {
                        message: format!("HTTP {status_code} redirect without Location header"),
                    }),
                    Some(loc) => Aria2Error::Recoverable(RecoverableError::HttpProtocolError {
                        message: format!("Failed to resolve redirect URL '{loc}'"),
                    }),
                }
            } else if status_code == 304 {
                Aria2Error::Recoverable(RecoverableError::HttpProtocolError {
                    message: "Got 304 without If-Modified-Since or If-None-Match".to_string(),
                })
            } else {
                crate::engine::http::sequential_download::classify_http_status(status)
            };
            return self.finalize_attempt(Err(error)).await;
        }
        let response_for_metadata = prepared_get
            .as_ref()
            .or(head_resp.as_ref())
            .map(|prepared| &prepared.response);
        if let Some(response) = response_for_metadata {
            self.group
                .recover()
                .observe_http_version(response.version() == reqwest::Version::HTTP_2);
        }
        let mut effective_uri = prepared_get
            .as_ref()
            .or(head_resp.as_ref())
            .map(|prepared| prepared.effective_uri.clone())
            .unwrap_or_else(|| uri.to_owned());
        let mut origin_sensitive_headers_allowed = prepared_get
            .as_ref()
            .or(head_resp.as_ref())
            .map(|prepared| prepared.origin_auth_allowed)
            .unwrap_or(true);

        // An explicit output name is authoritative. For an inferred HTTP
        // name, the first successful response is the metadata seam at which
        // Content-Disposition can replace the URL-derived basename, before
        // collision resolution, resume inspection, or allocation.
        if !self.output_name_explicit
            && !self.output_path_resolved
            && let Some(response) = response_for_metadata
            && response.status().is_success()
        {
            let filename = determine_filename_from_response(
                response,
                options.content_disposition_default_utf8,
            );
            if let Some(parent) = self.output_path.parent() {
                self.output_path = parent.join(filename);
                self.publish_output_path();
            }
        }

        let head_content_type = response_for_metadata.and_then(|response| {
            response
                .headers()
                .get(reqwest::header::CONTENT_TYPE)
                .and_then(|value| value.to_str().ok())
        });
        if let Some(content_type) = head_content_type {
            self.group.recover().set_content_type(content_type);
            if !options.dry_run && options.uses_memory_download_for_content_type(content_type) {
                self.group.recover().mark_in_memory_download();
                return self.execute_in_memory(uri).await;
            }
        }

        // An error response's Content-Length is its error page's, not the
        // file's (a 429 page would otherwise size allocation and resume).
        let mut total_length = if let Some(resp) =
            response_for_metadata.filter(|response| response.status().is_success())
        {
            resp.headers()
                .get(reqwest::header::CONTENT_LENGTH)
                .and_then(|v| v.to_str().ok())
                .and_then(|v| v.parse::<u64>().ok())
                .unwrap_or(0)
        } else {
            0
        };
        if total_length == 0 {
            total_length = known_total_length;
        }
        if let Some(size) = sized {
            total_length = size;
        }
        // Pathweft DL-38: an answer can say that the file is empty. Should that be
        // wrong, the download only gets a name of its own.
        let empty = sized == Some(0)
            || response_for_metadata.is_some_and(|response| {
                response.status().is_success()
                    && response.headers().get(reqwest::header::CONTENT_LENGTH).is_some_and(|v| v == "0")
            });

        // `dry_run` is a metadata-only HTTP operation. The HEAD above checks
        // availability and discovers the size, but no range probe, output
        // directory, collision resolution, resume inspection, allocation, or
        // GET request may follow it.
        if options.dry_run {
            self.completed_bytes = total_length;
            {
                let group = self.group.recover();
                group.set_total_length(total_length);
                group.update_progress(total_length);
                group.set_checksum_verified(true);
            }
            self.group.recover_mut().complete()?;
            self.completed = true;
            return Ok(());
        }

        if let Some(parent) = self.output_path.parent()
            && !parent.exists()
        {
            std::fs::create_dir_all(parent).map_err(|e| {
                Aria2Error::Fatal(crate::error::FatalError::Config(format!(
                    "Failed to create directory: {}",
                    e
                )))
            })?;
        }

        let mut supports_range = sized.is_some() && options.use_head && prepared_get.is_none();
        let mut probed_http_version = None;
        let mut range_auth_factory = prepared_get
            .as_ref()
            .or(head_resp.as_ref())
            .map(|prepared| Arc::clone(&prepared.auth_factory));
        let metadata_allows_probe = response_for_metadata
            .map(|response| response.status().is_success())
            .unwrap_or(known_total_length > 0);
        // Pathweft HOST-13: a single-connection or use-head=false download never
        // probes ranges; its payload request is the only request.
        let should_probe_range = options.split.unwrap_or(constants::DEFAULT_SPLIT) > 1
            && options.use_head
            && sized.is_none()
            && metadata_allows_probe
            && (total_length == 0 || total_length > constants::CONCURRENT_MIN_FILE_SIZE as u64)
            && (total_length > 0 || should_head || known_total_length > 0);
        if should_probe_range {
            let cookie_helper = self.create_cookie_helper();
            let cookie_header = reqwest::Url::parse(&effective_uri)
                .map(|url| cookie_helper.build_cookie_header_from_url(&url))
                .ok()
                .filter(|header| !header.is_empty());
            let target_scheme = reqwest::Url::parse(&effective_uri)
                .ok()
                .map(|url| url.scheme().to_owned())
                .unwrap_or_else(|| "http".to_owned());
            let (proxy_user, proxy_passwd) = options.proxy_credentials_for_scheme(&target_scheme);
            let auth_options = crate::http::AuthResolveOptions {
                http_auth_challenge: options.http_auth_challenge,
                no_netrc: options.no_netrc,
                http_user: options.http_user.clone(),
                http_passwd: options.http_passwd.clone(),
                ftp_user: options.ftp_user.clone(),
                ftp_passwd: options.ftp_passwd.clone(),
                proxy_user,
                proxy_passwd,
            };
            let prober =
                HttpSegmentDownloader::new_with_policy(&self.client, self.request_policy.clone())
                    .with_cookie_helper(cookie_helper);
            let prober = if let Some(auth_factory) = &range_auth_factory {
                prober.with_shared_auth_options(auth_options, Arc::clone(auth_factory))
            } else {
                prober.with_auth_options(auth_options, options.netrc_path.clone())
            }
            .with_origin_sensitive_headers_allowed(origin_sensitive_headers_allowed)
            .with_encrypted(encrypted);
            let probe_retry_policy =
                RetryPolicy::new(options.max_retries, options.retry_wait.saturating_mul(1000));
            let probe = {
                let mut work = HttpRangeProbeWork {
                    command: self,
                    prober: &prober,
                    uri: &effective_uri,
                    cookie_header: cookie_header.as_deref(),
                    retry_policy: probe_retry_policy,
                    adaptive_options: options.http_adaptive,
                };
                run_single_work_item(&mut work).await?
            };
            range_auth_factory = Some(prober.shared_auth_factory());
            supports_range = probe.supports_range;
            origin_sensitive_headers_allowed &= probe.origin_sensitive_headers_allowed;
            if probe.total_length > 0 {
                total_length = probe.total_length;
            }
            effective_uri = probe.effective_url;
            if effective_uri != uri {
                self.group
                    .recover_mut()
                    .add_redirect_uri(effective_uri.as_str());
            }
            info!(
                supports_range,
                total_length,
                final_url = %crate::session::session_entry::uri_for_log(&effective_uri),
                http_version = ?probe.version,
                "HTTP range capability probe completed"
            );
            probed_http_version = probe.version;
            if let Some(version) = probe.version {
                self.group
                    .recover()
                    .observe_http_version(version == reqwest::Version::HTTP_2);
            }
        }

        let original_path = self.output_path.clone();
        let mut own = self.output_path_resolved;
        if options.remove_control_file {
            let control_path =
                crate::filesystem::control_file::ControlFile::control_path_for(&original_path);
            match tokio::fs::remove_file(&control_path).await {
                Ok(()) => info!(path = %control_path.display(), "Removed requested control file"),
                Err(error) if error.kind() == std::io::ErrorKind::NotFound => {}
                Err(error) => {
                    return Err(Aria2Error::FileIo(format!(
                        "Failed to remove control file {}: {}",
                        control_path.display(),
                        error
                    )));
                }
            }
        }
        // Pathweft HOST-13: without HEAD the download's own answer is in hand.
        let answered = !options.use_head
            && prepared_get
                .as_ref()
                .is_some_and(|prepared| prepared.response.status().is_success());
        if !self.output_path_resolved {
            // Pathweft DL-38: a download that got anywhere before this was written
            // down for it had the name it asks for.
            let own_output = options.pathweft_output.as_deref().map(std::path::PathBuf::from).or_else(|| {
                (self.group.recover().completed_length() > 0).then(|| original_path.clone())
            });
            self.output_path = global_registry()
                .resolve_with_policy(
                    &original_path,
                    OutputPathPolicy {
                        allow_overwrite: options.allow_overwrite,
                        auto_file_renaming: options.auto_file_renaming,
                        continue_download: options.continue_download,
                        check_integrity: self.check_integrity,
                        // A size the service was told stands in where no answer gave one.
                        total_length: (total_length > 0 || empty)
                            .then_some(total_length)
                            .or(options.pathweft_size),
                        // What the address or its mirror cannot go on with is emptied.
                        from_start: answered || !options.always_resume,
                        own_output: own_output.clone(),
                    },
                )
                .await?;
            own = own_output.is_some_and(|before| before == self.output_path);
            self.output_path_resolved = true;
            self.group.recover_mut().set_own_output(Some(&self.output_path));
        } else {
            // A mirror failover re-enters this attempt with the same command.
            // Reclaim the already-resolved path instead of applying the
            // filesystem collision policy a second time and renaming the
            // partial/preallocated output.
            self.output_path = global_registry().resolve(&self.output_path).await;
        }
        if self.output_path != original_path {
            info!(
                "Filename collision resolved: '{}' -> '{}'",
                original_path.display(),
                self.output_path.display()
            );
        }
        self.publish_output_path();

        let continue_download = options.continue_download;
        let resume_helper = ResumeHelper::new(&self.output_path, continue_download);
        let mut resume_state = match resume_helper.detect(total_length).await {
            Ok(state) => state,
            Err(error) => {
                self.release_output_path().await;
                return Err(error);
            }
        };

        // Pathweft DL-37: what is there is of a file of another size, from
        // another address of this download. Nothing of it fits.
        let of_another_size = resume_state.control_file.as_ref().is_some_and(|kept| {
            total_length > 0 && kept.total_length() > 0 && kept.total_length() != total_length
        });
        // A resolver mirror change permits restarting, but raw file length
        // cannot establish that the partial file belongs to this new mirror.
        let unverified_mirror = !options.always_resume
            && resume_state.existing_length > 0
            // Pathweft DL-38: a whole file another download left is not emptied.
            && (!resume_state.is_complete || own)
            && resume_state.control_file.as_ref().is_none_or(|kept| kept.total_length() == 0);
        if of_another_size || unverified_mirror {
            info!(total_length, "The existing file cannot be matched to this address, starting over");
            if let Err(error) = self.prepare_fresh_download().await {
                self.release_output_path().await;
                return Err(error);
            }
            resume_state = crate::filesystem::resume_helper::ResumeState {
                existing_length: 0,
                control_file: None,
                start_offset: 0,
                should_resume: false,
                is_complete: false,
            };
        }

        // Pathweft DL-40: a full-size file without a checkpoint can be space
        // that was only reserved. The progress kept in the session says how
        // much was written; a little less than that is trusted.
        if resume_state.is_complete && resume_state.control_file.is_none() {
            let reached = self.group.recover().completed_length();
            if (reached > 0 || known_total_length > 0) && reached < total_length {
                resume_state.is_complete = false;
                resume_state.start_offset = reached.saturating_sub(16 * 1024 * 1024);
                resume_state.should_resume = resume_state.start_offset > 0;
                resume_state.existing_length = resume_state.start_offset;
            }
        }

        // Pathweft HOST-13: without HEAD the name came with the download's own
        // answer, so the address has been used. What is there under that name
        // could only go on with a second request: the answer in hand is taken
        // from its beginning instead.
        let finished = resume_state.is_complete
            && !self.group.recover().is_paused_flag()
            && !options.allow_overwrite;
        if answered
            && !finished
            && (resume_state.existing_length > 0 || resume_state.control_file.is_some())
        {
            info!("The address works for one request, starting over with its answer");
            if let Err(error) = self.prepare_fresh_download().await {
                self.release_output_path().await;
                return Err(error);
            }
            resume_state = crate::filesystem::resume_helper::ResumeState {
                existing_length: 0,
                control_file: None,
                start_offset: 0,
                should_resume: false,
                is_complete: false,
            };
        }

        // When resuming from a paused state, never short-circuit as "complete" --
        // the file on disk may be a preallocated sparse file that matches
        // total_length but hasn't actually been fully written. A download that
        // was explicitly paused by the user must always continue from where it
        // left off, relying on the control file's bitfield to determine which
        // ranges still need fetching.
        let was_paused = self.group.recover().is_paused_flag();

        if resume_state.is_complete
            && !was_paused
            && !self.check_integrity
            && !options.allow_overwrite
        {
            info!(
                "File already exists completely, skipping download: {} ({} bytes)",
                self.output_path.display(),
                resume_state.existing_length
            );
            self.completed_bytes = resume_state.existing_length;
            {
                let g = self.group.recover();
                g.set_total_length(self.completed_bytes);
                g.update_progress(self.completed_bytes);
                g.set_completed_length(self.completed_bytes);
            }
            if encrypted {
                // The service stopped between the last byte and the check.
                return self.finalize_attempt(Ok(())).await;
            }
            {
                let mut g = self.group.recover_mut();
                g.complete()?;
            }
            self.completed = true;
            self.release_output_path().await;
            return Ok(());
        }

        // Final cancellation check before kicking off the (potentially long)
        // network transfer. If the task was removed during the HEAD probe or
        // resume detection, abort now rather than downloading data that will
        // just be discarded. This is placed before spawn_progress_aggregator
        // so a cancelled task does not spawn an unnecessary aggregator task.
        // Release the registered output path so future downloads can reuse
        // the filename.
        if let Err(e) = self.check_cancelled() {
            self.release_output_path().await;
            return Err(e);
        }

        // Initialize tail reclaim progress tracking before the download loop.
        // Mirrors C++ DownloadCommand constructor which initializes
        // lastTailReclaimSessionDownloadLength_ to 0.
        self.update_tail_reclaim_progress();

        let download_result: Result<()> = async {
            if self
                .verify_existing_integrity(total_length, &mut resume_state)
                .await?
            {
                return Ok(());
            }

            let requested_split = options.split.unwrap_or(constants::DEFAULT_SPLIT);
            let min_split_size = self.group.recover().effective_min_split_size();
            let split = crate::engine::http::concurrent_download::effective_segment_count(
                total_length,
                requested_split,
                min_split_size,
            );

            let concurrent = self.should_use_concurrent(total_length, supports_range, split)
                && !options.http_accept_gzip;
            let strategy = file_allocation::AllocationStrategy::from_str(&self.file_allocation);
            if total_length > 0 && strategy != file_allocation::AllocationStrategy::None {
                let piece_length = concurrent.then(|| {
                    crate::engine::http::concurrent_download::fixed_piece_size::resolve_http_piece_length(
                        total_length, &resume_state, options.piece_length,
                    )
                }).transpose()?;
                match checkpoint_before_allocation(&self.output_path, total_length, piece_length, &mut resume_state).await {
                    Ok(true) => {
                        let (gid, cancel, notify) = {
                            let group = self.group.recover();
                            (
                                group.gid().value(),
                                group.allocation_cancel_token(),
                                Arc::clone(&group.lifecycle_notify),
                            )
                        };
                        file_allocation_man::enqueue_path_with_cancel(
                            &file_allocation_man::shared(),
                            &self.output_path,
                            total_length,
                            strategy,
                            self.secure_falloc,
                            gid,
                            cancel,
                            Some(notify),
                        )
                        .await?;
                    }
                    Ok(false) => (),
                    Err(error) => warn!(%error, "Skipping HTTP allocation without a durable checkpoint"),
                }
            }

            let cookie_helper = self.create_cookie_helper();
            let progress_updater = self.create_progress_updater();

            if concurrent {
                // A full prepared response cannot satisfy segmented range
                // requests. Drop it before entering the concurrent adapter.
                let _ = prepared_get.take();
                if resume_state.should_resume {
                    info!(
                        "Concurrent mode + resume: existing {} bytes, continuing from offset {}",
                        resume_state.existing_length, resume_state.start_offset
                    );
                }
                let max_retries = options.max_retries;
                let target_scheme = reqwest::Url::parse(&effective_uri)
                    .ok()
                    .map(|url| url.scheme().to_owned())
                    .unwrap_or_else(|| "http".to_string());
                let (proxy_user, proxy_passwd) = options.proxy_credentials_for_scheme(
                    &target_scheme,
                );
                let auth_options = crate::http::AuthResolveOptions {
                    http_auth_challenge: options.http_auth_challenge,
                    no_netrc: options.no_netrc,
                    http_user: options.http_user.clone(),
                    http_passwd: options.http_passwd.clone(),
                    ftp_user: options.ftp_user.clone(),
                    ftp_passwd: options.ftp_passwd.clone(),
                    proxy_user,
                    proxy_passwd,
                };
                let fallback_auth_factory = range_auth_factory.clone();
                let fallback_auth_options = auth_options.clone();
                let progress_arc = Arc::clone(&self.progress);
                let mut concurrent_downloader = ConcurrentDownloader::new(
                    Arc::clone(&self.client),
                    self.output_path.clone(),
                    self.request_policy.clone(),
                    auth_options,
                    options.netrc_path.clone(),
                    cookie_helper.clone(),
                    progress_updater.clone(),
                    Arc::clone(&self.group),
                    progress_arc,
                    self.mmap_threshold,
                    self.file_allocation.clone(),
                    self.global_limiter.clone(),
                )
                .with_range_clients(Arc::clone(&self.range_clients))
                .with_origin_sensitive_headers_allowed(origin_sensitive_headers_allowed)
                .with_encrypted(encrypted)
                // Without a word about it each connection would be opened by asking for one byte.
                .with_initial_http_version(
                    &effective_uri,
                    probed_http_version.or(sized.map(|_| reqwest::Version::HTTP_11)),
                );
                if let Some(auth_factory) = range_auth_factory.as_ref() {
                    concurrent_downloader =
                        concurrent_downloader.with_shared_auth_factory(Arc::clone(auth_factory));
                }
                let outcome = concurrent_downloader.execute_with_retry(
                    uri,
                    &effective_uri,
                    total_length,
                    &resume_state,
                    max_retries,
                ).await;
                match outcome {
                    Ok(ConcurrentDownloadResult::Complete) => return Ok(()),
                    Ok(ConcurrentDownloadResult::Fallback { completed_ranges }) => {
                        warn!(
                            "Concurrent download falling back to sequential mode, preserving {} completed ranges",
                            completed_ranges.len()
                        );
                        let retry_policy = RetryPolicy::new(options.max_retries, options.retry_wait * 1000);
                        let mut sequential_downloader = SequentialDownloader::new(
                            Arc::clone(&self.client),
                            self.output_path.clone(),
                            self.request_policy.clone(),
                            cookie_helper,
                            progress_updater,
                            Arc::clone(&self.group),
                            Arc::clone(&self.progress),
                            self.global_limiter.clone(),
                        )
                        .with_outbound_network_policy(Arc::clone(
                            &self.outbound_network_policy,
                        ))
                        .with_dns_resolver(self.dns_resolver.clone())
                        // Pathweft DL-21: starts at the first address again, see below.
                        .with_origin_sensitive_headers_allowed(true);
                        if let Some(auth_factory) = fallback_auth_factory {
                            sequential_downloader = sequential_downloader.with_shared_auth_options(
                                auth_factory,
                                fallback_auth_options,
                            );
                        }
                        let result = sequential_downloader.execute_with_gaps_with_retry(
                            uri,
                            total_length,
                            &completed_ranges,
                            &retry_policy,
                        ).await;
                        drop(sequential_downloader);
                        return result;
                    }
                    // Pathweft HOST-17: nobody asked before whether the server gives ranges. It does not, so the file comes whole.
                    Err(Aria2Error::Recoverable(RecoverableError::CannotResume))
                        if sized.is_some()
                            && !resume_state.should_resume
                            && self.group.recover().completed_length() == 0 =>
                    {
                        info!("The server gives no ranges, asking for the whole file");
                        self.prepare_fresh_download().await?;
                        resume_state = crate::filesystem::resume_helper::ResumeState {
                            existing_length: 0,
                            control_file: None,
                            start_offset: 0,
                            should_resume: false,
                            is_complete: false,
                        };
                    }
                    Err(e) => return Err(e),
                }
            }

            let retry_policy = RetryPolicy::new(options.max_retries, options.retry_wait * 1000);
            let mut sequential_downloader = SequentialDownloader::new(
                Arc::clone(&self.client),
                self.output_path.clone(),
                self.request_policy.clone(),
                cookie_helper,
                progress_updater,
                Arc::clone(&self.group),
                Arc::clone(&self.progress),
                self.global_limiter.clone(),
            )
            .with_outbound_network_policy(Arc::clone(&self.outbound_network_policy))
            .with_dns_resolver(self.dns_resolver.clone())
            // Pathweft DL-21: this one starts at the link's first address again and drops the sign-in itself when it is sent on to
            // another host. Told by the HEAD request that the link leads elsewhere, it asked the first host without the sign-in.
            .with_origin_sensitive_headers_allowed(true);
            if let Some(prepared) = prepared_get.take() {
                sequential_downloader = sequential_downloader.with_prepared_response(prepared);
            }
            let result = sequential_downloader.execute_with_retry(
                uri,
                &resume_state,
                total_length,
                &retry_policy,
            ).await;
            drop(sequential_downloader);
            result
        }
        .await;

        self.finalize_attempt(download_result).await
    }

    pub(super) fn publish_output_path(&self) {
        self.group
            .recover()
            .set_resolved_output_path(self.output_path.to_string_lossy());
    }
}

/// Only allocate after a restart can distinguish the reserved tail from data.
async fn checkpoint_before_allocation(
    output: &std::path::Path,
    total: u64,
    piece_length: Option<u32>,
    resume: &mut crate::filesystem::resume_helper::ResumeState,
) -> Result<bool> {
    use crate::filesystem::{control_file::ControlFile, durability};

    if let Some(kept) = resume.control_file.as_ref() {
        // Segment setup replaces a checkpoint of a different layout. Do not
        // extend the file before that replacement has been saved.
        return Ok(kept.total_length() == total && !kept.is_torrent_checkpoint()
            && piece_length.is_none_or(|piece| kept.piece_length() == Some(piece)
                && kept.bitfield().len() as u64 == total.div_ceil(u64::from(piece)).div_ceil(8)));
    }
    let prefix = if resume.should_resume { resume.start_offset } else { 0 };
    if prefix > 0 {
        durability::sync_existing_payload(output).await?;
    }
    let path = ControlFile::control_path_for(output);
    durability::remove_file(&path).await?;
    let mut control = match piece_length {
        Some(piece) => ControlFile::open_or_create_with_piece_length(&path, total, piece).await?,
        None => ControlFile::open_or_create(&path, total, 1).await?,
    };
    control.record_completed_prefix(prefix);
    control.save().await?;
    // Pass the same layout to segmented setup so it does not discard the
    // sidecar that protects the allocation. Sequential fallback still knows
    // whether its requested offset originally came from raw file length.
    if piece_length.is_some() {
        resume.control_file = Some(control);
    }
    Ok(true)
}

pub(super) fn is_hls_playlist_uri(uri: &str) -> bool {
    url::Url::parse(uri).is_ok_and(|url| {
        matches!(url.scheme(), "http" | "https")
            && url.path().to_ascii_lowercase().ends_with(".m3u8")
    })
}
