-- 035 (032 on the deals-v2 branch, 034 before the polygon-stage merge): Deals V2 (owner, 2026-11-25: "we should control which data every party sees"). Finer control on top of the rule of
-- 034 (a party sees a task when one of their roles is in play there) - it only ever hides, never shows more:
--   - per party: whether they see the property (the deal's Assets and the 2D / 3D view);
--   - per task and per document: the parties (by Contact) it is hidden from, e.g. the seller's lawyer on the buyer's papers.
-- Adds only: one column (default = as before) and two tables.

ALTER TABLE deal_party ADD COLUMN can_see_assets TINYINT(1) NOT NULL DEFAULT 1 COMMENT '0 = this party sees no Asset and no map in the portal';

CREATE TABLE deal_task_hidden (
  deal_task_id BIGINT NOT NULL,
  contact_id BIGINT NOT NULL,
  created_utc DATETIME(3) NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  PRIMARY KEY (deal_task_id, contact_id),
  KEY ix_deal_task_hidden_contact (contact_id),
  CONSTRAINT fk_deal_task_hidden_task FOREIGN KEY (deal_task_id) REFERENCES deal_task (deal_task_id) ON DELETE CASCADE,
  CONSTRAINT fk_deal_task_hidden_contact FOREIGN KEY (contact_id) REFERENCES contact (contact_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE deal_document_hidden (
  file_attachment_id BIGINT NOT NULL,
  contact_id BIGINT NOT NULL,
  created_utc DATETIME(3) NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  PRIMARY KEY (file_attachment_id, contact_id),
  KEY ix_deal_document_hidden_contact (contact_id),
  CONSTRAINT fk_deal_document_hidden_file FOREIGN KEY (file_attachment_id) REFERENCES file_attachment (file_attachment_id) ON DELETE CASCADE,
  CONSTRAINT fk_deal_document_hidden_contact FOREIGN KEY (contact_id) REFERENCES contact (contact_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
