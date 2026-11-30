use super::{ClientSession, Task};

impl ClientSession<'_> {
    pub async fn recent_tasks(mut self) -> Result<Vec<Task>, sqlx::Error> {
        let now = self.now_ms().await?;
        let rows = sqlx::query_as::<_, Task>(task_sql!(
            "select",
            "from oliver.tasks where owner_id = $1
             order by accepted_unix_ms desc, task_id desc limit 20"
        ))
        .bind(self.owner_id)
        .fetch_all(&mut *self.tx)
        .await?;
        self.tx.commit().await?;
        Ok(rows.into_iter().map(|task| task.at(now)).collect())
    }
}
