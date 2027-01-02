//! A torrent that TorBox keeps as one packed archive (#1016): that is not the torrent's files, so whoever wants some of them has the torrent
//! fetched on this PC. Only the owner's add of a whole torrent takes the archive, as all that he asked for is in it.

use super::*;

const PACKED: &str = "TorBox has this torrent only as one packed archive";
const NOT_HERE: &str = "TorBox has this torrent only as one packed archive, and this program may not start torrents on this PC";

/// Whether TorBox's list is not the one of the files that this job is about.
pub(super) fn lacks_files(job: &Job, e: &Entry, own: Option<&[String]>) -> bool {
    e.is_pack(own) || own.is_some() && match_torbox_files(&e.files, &job.selected_paths, &e.name).len() != job.selected_paths.len()
}

impl Links {
    /// The paths of the torrent's files, when the job or another one for the same torrent has its torrent file.
    pub(super) fn own_files(&self, job: &Job, e: &Entry) -> Option<Vec<String>> {
        let kept: Vec<PathBuf> = {
            let s = self.store();
            let aside = s.through.rows(&s.jobs).map(|(j, _)| j);
            let same = |j: &&Job| j.id == job.id || !e.hash.is_empty() && j.hash == e.hash;
            s.jobs.iter().chain(aside).filter(same).filter_map(|j| if let Work::Torrent { path } = &j.work { Some(path.clone()) } else { None }).collect()
        };
        kept.iter().find_map(|path| {
            let files = crate::resolver::opened::files_inside(&std::fs::read(path).ok()?);
            Some(files.into_iter().map(|f| f.path).filter(|p| !is_padding(p)).collect::<Vec<_>>()).filter(|all| !all.is_empty())
        })
    }

    pub(super) async fn take_pack(&self, job: &Job, e: &Entry) {
        // It may have been paused or taken away while another one was handed over. A paused one comes here again once it goes on.
        let Some(job) = self.store().jobs.iter().find(|j| j.id == job.id && !j.paused).cloned() else { return };
        if job.asked.is_some() || self.programs.knows(&job.id) {
            let here = job.asked.as_ref().is_some_and(|a| a.upload);
            self.refused_one(&job, if here { PACKED } else { NOT_HERE }).await;
            return;
        }
        match self.wants_some(&job).await {
            Some(false) => self.split_one(&job, Section::Torrents, e, None),
            Some(true) => {
                tracing::info!("{PACKED}: {} is fetched here", job.id);
                self.without_torbox(&job, PACKED.into()).await;
            }
            None => self.edit(&job.id, |j| { j.after = now() + 5; j.note = "Waiting for the downloads engine".into(); }),
        }
    }

    /// Whether the owner chose files of this torrent, or is to choose them once they are known. None: the engine, which has that setting, did
    /// not answer.
    async fn wants_some(&self, job: &Job) -> Option<bool> {
        let Work::Magnet { link } = &job.work else { return Some(!job.selected_paths.is_empty()) };
        if !job.selected_paths.is_empty() || aria2_protocol::bittorrent::magnet::files_in_link(link).is_some() {
            return Some(true);
        }
        match job.options.get("pause-metadata") {
            Some(set) => Some(set == "true" || *set == json!(true)),
            None => Some(self.global_options().await.ok()?.get("pause-metadata").is_some_and(|set| set == "true")),
        }
    }
}

#[cfg(test)]
pub(in crate::links) mod tests;
