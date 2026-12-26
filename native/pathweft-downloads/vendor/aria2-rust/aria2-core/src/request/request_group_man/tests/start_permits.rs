use super::*;

fn add_dummy(man: &RequestGroupMan, name: &str) -> GroupId {
    man.add_group(
        vec![format!("http://example.com/{name}")],
        DownloadOptions::default(),
    )
    .unwrap()
}

#[test]
fn permits_off_promotes_by_max_concurrent() {
    let man = RequestGroupMan::new();
    man.set_max_concurrent(1);
    let g1 = add_dummy(&man, "a.bin");
    let _g2 = add_dummy(&man, "b.bin");

    let promoted = man.fill_from_reserver();
    assert_eq!(promoted.len(), 1);
    assert_eq!(promoted[0].recover().gid(), g1);
    assert_eq!(man.active.len(), 1);
    assert_eq!(man.reserved.len(), 1);
}

#[tokio::test]
async fn a_permit_wakes_the_engine_and_none_outlives_its_mode() {
    let man = RequestGroupMan::new();
    man.set_max_concurrent(1);
    let permits = man.start_permits();
    let g1 = add_dummy(&man, "a.bin");
    assert!(!permits.grant(g1) && !permits.has_any(), "off: no permit");

    permits.enable();
    assert!(permits.grant(g1));
    tokio::time::timeout(std::time::Duration::from_secs(5), permits.changed())
        .await
        .expect("a permit wakes the engine loop");
    permits.end_at(1);
    tokio::time::timeout(std::time::Duration::from_secs(5), permits.changed())
        .await
        .expect("leaving the mode wakes it too");
    assert!(permits.settle(1) && !permits.has_any());
}

#[test]
fn permits_on_without_permits_starts_nothing() {
    let man = RequestGroupMan::new();
    man.set_max_concurrent(5);
    man.start_permits().enable();
    add_dummy(&man, "a.bin");
    add_dummy(&man, "b.bin");

    let promoted = man.fill_from_reserver();
    assert!(promoted.is_empty());
    assert_eq!(man.active.len(), 0);
    assert_eq!(man.reserved.len(), 2);
}

#[test]
fn permits_promote_matching_group_preserve_order_and_consume_permit() {
    let man = RequestGroupMan::new();
    man.set_max_concurrent(1);
    let permits = man.start_permits();
    permits.enable();

    let g1 = add_dummy(&man, "a.bin");
    let g2 = add_dummy(&man, "b.bin");
    let g3 = add_dummy(&man, "c.bin");

    permits.grant(g2);
    let promoted = man.fill_from_reserver();
    assert_eq!(promoted.len(), 1);
    assert_eq!(promoted[0].recover().gid(), g2);
    assert!(!permits.has(g2), "permit must be consumed on promotion");

    // Queue order of remaining groups is preserved: g1 before g3.
    let waiting = man.get_waiting_groups();
    assert_eq!(waiting.len(), 2);
    assert_eq!(waiting[0].recover().gid(), g1);
    assert_eq!(waiting[1].recover().gid(), g3);

    // Paused group drops its permit and stays reserved.
    man.pause_group(g1).unwrap();
    permits.grant(g1);
    let promoted = man.fill_from_reserver();
    assert!(promoted.is_empty());
    assert!(!permits.has(g1), "paused group must drop its permit");
}

#[test]
fn permits_on_reduce_to_limit_pauses_nothing() {
    let man = RequestGroupMan::new();
    man.set_max_concurrent(1);
    let permits = man.start_permits();
    permits.enable();

    let g1 = add_dummy(&man, "a.bin");
    let g2 = add_dummy(&man, "b.bin");
    permits.grant(g1);
    permits.grant(g2);
    let promoted = man.fill_from_reserver();
    assert_eq!(promoted.len(), 2);
    assert_eq!(man.active_count(), 2);

    assert_eq!(man.reduce_to_limit(), 0);
    assert_eq!(man.active_count(), 2);
}

#[test]
fn permits_end_at_does_not_admit_by_old_number() {
    let man = RequestGroupMan::new();
    man.set_max_concurrent(5);
    let permits = man.start_permits();
    permits.enable();

    let g1 = add_dummy(&man, "a.bin");
    let g2 = add_dummy(&man, "b.bin");
    let _g3 = add_dummy(&man, "c.bin");

    // Leaving permit mode for max=2 while engine is still at 5: must not admit by 5.
    permits.end_at(2);
    assert!(man.fill_from_reserver().is_empty());
    assert!(permits.is_enabled());

    // Once engine max_concurrent becomes 2, end_at settles and promotes by 2.
    man.set_max_concurrent(2);
    let promoted = man.fill_from_reserver();
    assert!(!permits.is_enabled());
    assert_eq!(promoted.len(), 2);
    assert_eq!(promoted[0].recover().gid(), g1);
    assert_eq!(promoted[1].recover().gid(), g2);
}
