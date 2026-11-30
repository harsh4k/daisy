use oliver_protocol::v1::{EffectOutcome, EffectResult};
use oliver_windows_worker::journal::Journal;
use uuid::Uuid;

#[tokio::test]
async fn journal_never_restarts_an_issued_effect_after_reopen() {
    let path =
        std::env::temp_dir().join(format!("oliver-effect-journal-{}.sqlite3", Uuid::new_v4()));
    let journal = Journal::open(&path).await.unwrap();
    assert!(journal.begin("unconfirmed").await.unwrap());
    assert!(journal.begin("observed").await.unwrap());
    let observed = EffectResult {
        permit_id: "observed".into(),
        outcome: EffectOutcome::Opened as i32,
        evidence_id: Uuid::new_v4().to_string(),
    };
    journal.finish(&observed).await.unwrap();
    journal.close().await;

    let reopened = Journal::open(&path).await.unwrap();
    assert!(!reopened.begin("unconfirmed").await.unwrap());
    assert!(!reopened.begin("observed").await.unwrap());
    let pending = reopened.pending().await.unwrap();
    assert_eq!(pending[0].permit_id, "unconfirmed");
    assert_eq!(pending[0].outcome, EffectOutcome::Unknown as i32);
    assert_eq!(pending[1], observed);
    reopened.acknowledge("observed").await.unwrap();
    assert_eq!(reopened.pending().await.unwrap().len(), 1);
    reopened.close().await;
    std::fs::remove_file(&path).unwrap();
}
