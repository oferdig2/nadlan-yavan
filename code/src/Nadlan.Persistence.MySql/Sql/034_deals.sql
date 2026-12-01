-- 034 (031 on the deals branch, 033 before the polygon-stage merge): Deals (owner + Alon, 2026-11-23; AI/Remarks/CodingAgent-Deals-2026-11-23.md). A deal is one real-estate case run by
-- the office: a status, its Assets, parties (a Contact with a role on this deal), tasks with the roles in play, and
-- documents on the tasks. Parties sign in to the deals portal and see only the tasks where one of their roles is in play.
-- Adds only: one column on contact_role, new tables, and new rows (roles, statuses, templates, a file type, two page
-- permissions, two security roles). No existing row changes.

-- Contact roles are the one role list for deals too (owner, 2026-11-23). Buyer, Seller and Office are fields of a deal:
-- "system" rows keep their code and stay active (ReferenceAdminService), and the contact editor doesn't offer them.
-- Only rows made here are system rows: a role an Admin made earlier with one of these codes stays as it is.
ALTER TABLE contact_role ADD COLUMN is_system TINYINT(1) NOT NULL DEFAULT 0 COMMENT '1 = used by Deals (Buyer, Seller, Office): code fixed, always active';

INSERT INTO contact_role (code, name, sort_order, is_system)
SELECT 'BUYER', 'Buyer', (SELECT COALESCE(MAX(x.sort_order), 0) + 10 FROM (SELECT sort_order FROM contact_role) x), 1
WHERE NOT EXISTS (SELECT 1 FROM contact_role WHERE code = 'BUYER');

INSERT INTO contact_role (code, name, sort_order, is_system)
SELECT 'SELLER', 'Seller', (SELECT COALESCE(MAX(x.sort_order), 0) + 10 FROM (SELECT sort_order FROM contact_role) x), 1
WHERE NOT EXISTS (SELECT 1 FROM contact_role WHERE code = 'SELLER');

INSERT INTO contact_role (code, name, sort_order, is_system)
SELECT 'OFFICE', 'Office', (SELECT COALESCE(MAX(x.sort_order), 0) + 10 FROM (SELECT sort_order FROM contact_role) x), 1
WHERE NOT EXISTS (SELECT 1 FROM contact_role WHERE code = 'OFFICE');

INSERT INTO contact_role (code, name, sort_order)
SELECT 'NOTARY', 'Notary', (SELECT COALESCE(MAX(x.sort_order), 0) + 10 FROM (SELECT sort_order FROM contact_role) x)
WHERE NOT EXISTS (SELECT 1 FROM contact_role WHERE code = 'NOTARY');

INSERT INTO contact_role (code, name, sort_order)
SELECT 'ACCOUNTANT', 'Accountant', (SELECT COALESCE(MAX(x.sort_order), 0) + 10 FROM (SELECT sort_order FROM contact_role) x)
WHERE NOT EXISTS (SELECT 1 FROM contact_role WHERE code = 'ACCOUNTANT');

-- Admin-editable lists, the shape of asset_status. Closed statuses end a deal / a task (the list's "open" filter).
CREATE TABLE deal_status (
  deal_status_id INT NOT NULL AUTO_INCREMENT,
  code VARCHAR(40) NOT NULL,
  name VARCHAR(100) NOT NULL,
  map_color CHAR(7) NOT NULL DEFAULT '#2563eb',
  is_closed TINYINT(1) NOT NULL DEFAULT 0,
  is_active TINYINT(1) NOT NULL DEFAULT 1,
  sort_order INT NOT NULL DEFAULT 0,
  PRIMARY KEY (deal_status_id),
  UNIQUE KEY uq_deal_status_code (code)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

-- The old Airtable system's statuses (Design-Deals-2026-11-23.md).
INSERT INTO deal_status (code, name, map_color, is_closed, sort_order) VALUES
  ('POTENTIAL', 'Potential deal', '#64748b', 0, 10),
  ('NEGOTIATION', 'Price under negotiation', '#2563eb', 0, 20),
  ('SELLER_DOCS', 'Seller documents pending', '#d97706', 0, 30),
  ('FINAL_SIGNED', 'Final agreement signed – Land Registry submission pending', '#7c3aed', 0, 40),
  ('FINAL_SUBMITTED', 'Final agreement submitted – Land Registry certificate pending', '#9333ea', 0, 50),
  ('CERT_RECEIVED', 'Certificate received from Land Registry', '#0d9488', 0, 60),
  ('SOLD', 'Sold', '#16a34a', 1, 70),
  ('FAILED', 'Failed', '#dc2626', 1, 80),
  ('ARCHIVED', 'Archived', '#94a3b8', 1, 90);

CREATE TABLE deal_task_status (
  deal_task_status_id INT NOT NULL AUTO_INCREMENT,
  code VARCHAR(40) NOT NULL,
  name VARCHAR(100) NOT NULL,
  map_color CHAR(7) NOT NULL DEFAULT '#2563eb',
  is_closed TINYINT(1) NOT NULL DEFAULT 0,
  is_active TINYINT(1) NOT NULL DEFAULT 1,
  sort_order INT NOT NULL DEFAULT 0,
  PRIMARY KEY (deal_task_status_id),
  UNIQUE KEY uq_deal_task_status_code (code)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

INSERT INTO deal_task_status (code, name, map_color, is_closed, sort_order) VALUES
  ('OPEN', 'Open', '#64748b', 0, 10),
  ('IN_PROGRESS', 'In progress', '#2563eb', 0, 20),
  ('WAITING', 'Waiting', '#d97706', 0, 30),
  ('PROBLEM', 'Problem', '#dc2626', 0, 40),
  ('DONE', 'Done', '#16a34a', 1, 50),
  ('NOT_NEEDED', 'Not needed', '#94a3b8', 1, 60);

-- Task templates (Admin edits them): a deal's task is a copy, so editing a template later changes no deal.
CREATE TABLE deal_task_template (
  deal_task_template_id INT NOT NULL AUTO_INCREMENT,
  name VARCHAR(200) NOT NULL,
  description TEXT NULL,
  group_name VARCHAR(100) NULL,
  sort_order INT NOT NULL DEFAULT 0,
  is_active TINYINT(1) NOT NULL DEFAULT 1,
  created_utc DATETIME(3) NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  updated_utc DATETIME(3) NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  PRIMARY KEY (deal_task_template_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

-- The roles in play on a template; can_upload = that role gets an upload spot on the task.
CREATE TABLE deal_task_template_role (
  deal_task_template_id INT NOT NULL,
  contact_role_id INT NOT NULL,
  can_upload TINYINT(1) NOT NULL DEFAULT 0,
  PRIMARY KEY (deal_task_template_id, contact_role_id),
  CONSTRAINT fk_dttr_template FOREIGN KEY (deal_task_template_id) REFERENCES deal_task_template (deal_task_template_id) ON DELETE CASCADE,
  CONSTRAINT fk_dttr_role FOREIGN KEY (contact_role_id) REFERENCES contact_role (contact_role_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

-- From Alon's buying process chart (AI/BUYING PROCESS (CHART).docx.pdf).
INSERT INTO deal_task_template (name, group_name, sort_order) VALUES
  ('Topographic plan of the plot (draft → notary check → final, online registration number ΚΗΔ)', 'Seller documents', 10),
  ('Digital ID of the property', 'Seller documents', 20),
  ('Municipality tax certificate', 'Seller documents', 30),
  ('ENFIA certificate (correct sqm in Taxisnet)', 'Seller documents', 40),
  ('Tax clearance of the seller', 'Seller documents', 50),
  ('Social insurance clearance of the seller', 'Seller documents', 60),
  ('Transfer tax (statements, acceptance, payment)', 'Transfer tax', 70),
  ('Pre-signatures', 'Contract', 80),
  ('Title check', 'Contract', 90),
  ('Deposit agreement', 'Contract', 100),
  ('Preliminary contract (+ translation)', 'Contract', 110),
  ('Final contract (+ translation)', 'Contract', 120),
  ('Contract of full payment of the purchase price', 'Contract', 130),
  ('Power of attorney', 'Contract', 140),
  ('Registration at the Land Registry (receipt + certificate)', 'Registration', 150),
  ('Cadastral registration (receipt + certificate)', 'Registration', 160);

INSERT INTO deal_task_template_role (deal_task_template_id, contact_role_id, can_upload)
SELECT t.deal_task_template_id, r.contact_role_id, x.up
FROM (
  SELECT 10 AS s, 'OFFICE' AS c, 0 AS up UNION ALL SELECT 10, 'ENGINEER', 1 UNION ALL SELECT 10, 'NOTARY', 1 UNION ALL SELECT 10, 'SELLER', 0
  UNION ALL SELECT 20, 'OFFICE', 0 UNION ALL SELECT 20, 'ENGINEER', 1 UNION ALL SELECT 20, 'NOTARY', 1 UNION ALL SELECT 20, 'SELLER', 0
  UNION ALL SELECT 30, 'OFFICE', 0 UNION ALL SELECT 30, 'SELLER', 1 UNION ALL SELECT 30, 'NOTARY', 0
  UNION ALL SELECT 40, 'OFFICE', 0 UNION ALL SELECT 40, 'ACCOUNTANT', 1 UNION ALL SELECT 40, 'NOTARY', 1 UNION ALL SELECT 40, 'SELLER', 0
  UNION ALL SELECT 50, 'OFFICE', 0 UNION ALL SELECT 50, 'NOTARY', 1 UNION ALL SELECT 50, 'SELLER', 1
  UNION ALL SELECT 60, 'OFFICE', 0 UNION ALL SELECT 60, 'NOTARY', 1 UNION ALL SELECT 60, 'SELLER', 1
  UNION ALL SELECT 70, 'OFFICE', 0 UNION ALL SELECT 70, 'NOTARY', 1 UNION ALL SELECT 70, 'SELLER', 0 UNION ALL SELECT 70, 'BUYER', 1
  UNION ALL SELECT 80, 'OFFICE', 0 UNION ALL SELECT 80, 'BUYER', 1
  UNION ALL SELECT 90, 'OFFICE', 0 UNION ALL SELECT 90, 'ATTORNEY', 1
  UNION ALL SELECT 100, 'OFFICE', 0 UNION ALL SELECT 100, 'BUYER', 1 UNION ALL SELECT 100, 'SELLER', 1 UNION ALL SELECT 100, 'ATTORNEY', 1
  UNION ALL SELECT 110, 'OFFICE', 0 UNION ALL SELECT 110, 'BUYER', 0 UNION ALL SELECT 110, 'SELLER', 0 UNION ALL SELECT 110, 'NOTARY', 1 UNION ALL SELECT 110, 'ATTORNEY', 1
  UNION ALL SELECT 120, 'OFFICE', 0 UNION ALL SELECT 120, 'BUYER', 0 UNION ALL SELECT 120, 'SELLER', 0 UNION ALL SELECT 120, 'NOTARY', 1 UNION ALL SELECT 120, 'ATTORNEY', 1
  UNION ALL SELECT 130, 'OFFICE', 0 UNION ALL SELECT 130, 'BUYER', 0 UNION ALL SELECT 130, 'SELLER', 0 UNION ALL SELECT 130, 'NOTARY', 1
  UNION ALL SELECT 140, 'OFFICE', 0 UNION ALL SELECT 140, 'BUYER', 1 UNION ALL SELECT 140, 'ATTORNEY', 1
  UNION ALL SELECT 150, 'OFFICE', 0 UNION ALL SELECT 150, 'NOTARY', 1 UNION ALL SELECT 150, 'ATTORNEY', 1 UNION ALL SELECT 150, 'BUYER', 0
  UNION ALL SELECT 160, 'OFFICE', 0 UNION ALL SELECT 160, 'ATTORNEY', 1 UNION ALL SELECT 160, 'BUYER', 0
) x
JOIN deal_task_template t ON t.sort_order = x.s
JOIN contact_role r ON r.code = x.c;

-- The deal. Price and internal notes are the office's: never sent to a party (PortalEndpoints).
-- Managed by its creator (and every Admin); a deleted user leaves the deal to the Admins.
CREATE TABLE deal (
  deal_id BIGINT NOT NULL AUTO_INCREMENT,
  title VARCHAR(200) NOT NULL,
  deal_status_id INT NOT NULL,
  internal_notes TEXT NULL,
  price DECIMAL(14,2) NULL,
  currency_code CHAR(3) NULL DEFAULT 'EUR',
  created_by_user_id BIGINT NULL,
  created_utc DATETIME(3) NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  updated_utc DATETIME(3) NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  closed_utc DATETIME(3) NULL,
  PRIMARY KEY (deal_id),
  KEY ix_deal_created_by (created_by_user_id),
  CONSTRAINT fk_deal_status FOREIGN KEY (deal_status_id) REFERENCES deal_status (deal_status_id),
  CONSTRAINT fk_deal_created_by FOREIGN KEY (created_by_user_id) REFERENCES app_user (user_id) ON DELETE SET NULL,
  CONSTRAINT ck_deal_price CHECK (price IS NULL OR price >= 0)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

-- Many to many (owner, 2026-11-23): an Asset can be in several deals, a deal can hold several Assets.
CREATE TABLE deal_asset (
  deal_id BIGINT NOT NULL,
  asset_id BIGINT NOT NULL,
  sort_order INT NOT NULL DEFAULT 0,
  created_utc DATETIME(3) NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  PRIMARY KEY (deal_id, asset_id),
  KEY ix_deal_asset_asset (asset_id),
  CONSTRAINT fk_deal_asset_deal FOREIGN KEY (deal_id) REFERENCES deal (deal_id) ON DELETE CASCADE,
  CONSTRAINT fk_deal_asset_asset FOREIGN KEY (asset_id) REFERENCES asset (asset_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

-- A party = a Contact with a role on this deal. One Contact may hold several roles; a role may have several Contacts.
-- Removing the row removes the party's access at once; their uploaded files stay on the deal.
CREATE TABLE deal_party (
  deal_party_id BIGINT NOT NULL AUTO_INCREMENT,
  deal_id BIGINT NOT NULL,
  contact_id BIGINT NOT NULL,
  contact_role_id INT NOT NULL,
  ownership_percent DECIMAL(6,3) NULL COMMENT 'Sellers: copied from parcel_legal_owner when suggested',
  notes VARCHAR(500) NULL COMMENT 'office only',
  created_by_user_id BIGINT NULL,
  created_utc DATETIME(3) NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  PRIMARY KEY (deal_party_id),
  UNIQUE KEY uq_deal_party (deal_id, contact_id, contact_role_id),
  KEY ix_deal_party_contact (contact_id),
  CONSTRAINT fk_deal_party_deal FOREIGN KEY (deal_id) REFERENCES deal (deal_id) ON DELETE CASCADE,
  CONSTRAINT fk_deal_party_contact FOREIGN KEY (contact_id) REFERENCES contact (contact_id),
  CONSTRAINT fk_deal_party_role FOREIGN KEY (contact_role_id) REFERENCES contact_role (contact_role_id),
  CONSTRAINT fk_deal_party_created_by FOREIGN KEY (created_by_user_id) REFERENCES app_user (user_id) ON DELETE SET NULL,
  CONSTRAINT ck_deal_party_percent CHECK (ownership_percent IS NULL OR (ownership_percent > 0 AND ownership_percent <= 100))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

CREATE TABLE deal_task (
  deal_task_id BIGINT NOT NULL AUTO_INCREMENT,
  deal_id BIGINT NOT NULL,
  deal_task_template_id INT NULL,
  name VARCHAR(200) NOT NULL,
  description TEXT NULL,
  group_name VARCHAR(100) NULL,
  sort_order INT NOT NULL DEFAULT 0,
  deal_task_status_id INT NOT NULL,
  waiting_for_role_id INT NULL COMMENT '"waiting for: Engineer"',
  reference_text VARCHAR(200) NULL COMMENT 'e.g. the plan''s ΚΗΔ number, a payment reference',
  party_note TEXT NULL COMMENT 'shown to the task''s parties',
  internal_note TEXT NULL COMMENT 'office only',
  created_by_user_id BIGINT NULL,
  created_utc DATETIME(3) NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  updated_utc DATETIME(3) NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  done_utc DATETIME(3) NULL,
  status_utc DATETIME(3) NOT NULL DEFAULT (UTC_TIMESTAMP(3)) COMMENT 'when the status last changed (the deal page, owner 2026-11-30)',
  PRIMARY KEY (deal_task_id),
  KEY ix_deal_task_deal (deal_id, sort_order),
  CONSTRAINT fk_deal_task_deal FOREIGN KEY (deal_id) REFERENCES deal (deal_id) ON DELETE CASCADE,
  CONSTRAINT fk_deal_task_template FOREIGN KEY (deal_task_template_id) REFERENCES deal_task_template (deal_task_template_id) ON DELETE SET NULL,
  CONSTRAINT fk_deal_task_status FOREIGN KEY (deal_task_status_id) REFERENCES deal_task_status (deal_task_status_id),
  CONSTRAINT fk_deal_task_waiting FOREIGN KEY (waiting_for_role_id) REFERENCES contact_role (contact_role_id),
  CONSTRAINT fk_deal_task_created_by FOREIGN KEY (created_by_user_id) REFERENCES app_user (user_id) ON DELETE SET NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

-- The visibility rule: a party sees the task (and its documents) when one of their roles on the deal is in play here.
CREATE TABLE deal_task_role (
  deal_task_id BIGINT NOT NULL,
  contact_role_id INT NOT NULL,
  can_upload TINYINT(1) NOT NULL DEFAULT 0,
  PRIMARY KEY (deal_task_id, contact_role_id),
  CONSTRAINT fk_deal_task_role_task FOREIGN KEY (deal_task_id) REFERENCES deal_task (deal_task_id) ON DELETE CASCADE,
  CONSTRAINT fk_deal_task_role_role FOREIGN KEY (contact_role_id) REFERENCES contact_role (contact_role_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

-- Documents are files (file_attachment) attached to 'DealTask' (the task decides who sees it) or to 'Deal' (office only).
-- Where a document is lives only there; this table adds what a deal needs, and a file without a row is a Draft for the
-- office. assigned_to = the next handler ("Notary - to sign"); NULL = the office.
CREATE TABLE deal_document (
  file_attachment_id BIGINT NOT NULL,
  stage VARCHAR(10) NOT NULL DEFAULT 'Draft',
  assigned_to_deal_party_id BIGINT NULL,
  replaces_file_attachment_id BIGINT NULL COMMENT 'a new version of that document',
  updated_utc DATETIME(3) NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  PRIMARY KEY (file_attachment_id),
  CONSTRAINT fk_deal_document_file FOREIGN KEY (file_attachment_id) REFERENCES file_attachment (file_attachment_id) ON DELETE CASCADE,
  CONSTRAINT fk_deal_document_assigned FOREIGN KEY (assigned_to_deal_party_id) REFERENCES deal_party (deal_party_id) ON DELETE SET NULL,
  CONSTRAINT fk_deal_document_replaces FOREIGN KEY (replaces_file_attachment_id) REFERENCES file_attachment (file_attachment_id) ON DELETE SET NULL,
  CONSTRAINT ck_deal_document_stage CHECK (stage IN ('Draft', 'Final', 'Other'))
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;

ALTER TABLE file_attachment DROP CHECK ck_file_attachment_target;

ALTER TABLE file_attachment
  ADD CONSTRAINT ck_file_attachment_target CHECK (attached_to_type IN ('Parcel', 'Asset', 'Portfolio', 'Contact', 'User', 'MapDrop', 'Deal', 'DealTask'));

INSERT INTO file_type (code, name, category, sort_order)
SELECT 'DEAL_DOC', 'Deal document', 'Legal', 150
WHERE NOT EXISTS (SELECT 1 FROM file_type WHERE code = 'DEAL_DOC');

-- Two pages (owner, 2026-11-23: page permissions pick what a user opens and where they land). Admin has both already.
INSERT INTO permission (code, name, description, scope, resource_type, group_name, sort_order)
SELECT 'CREATE_DEALS', 'Deals', 'Create deals and run the ones you created: parties, tasks, documents, portal links.', 'Role', NULL, 'Pages', 8
WHERE NOT EXISTS (SELECT 1 FROM permission WHERE code = 'CREATE_DEALS');

INSERT INTO permission (code, name, description, scope, resource_type, group_name, sort_order)
SELECT 'USE_DEALS_PORTAL', 'Deals portal', 'The deals portal: your own deals as a party, their tasks and documents. With no other page, nothing else of GreekPlot.', 'Role', NULL, 'Pages', 9
WHERE NOT EXISTS (SELECT 1 FROM permission WHERE code = 'USE_DEALS_PORTAL');

-- The kinds of people on a deal (owner, 2026-11-23): the deals portal only, for now. An Admin can give a role more.
INSERT INTO security_role (code, name, description, is_system, sort_order)
SELECT 'CUSTOMER', 'Customer', 'A buyer or seller on a deal: the deals portal only.', 0, 100
WHERE NOT EXISTS (SELECT 1 FROM security_role WHERE code = 'CUSTOMER');

INSERT INTO security_role (code, name, description, is_system, sort_order)
SELECT 'LAWYER', 'Lawyer', 'A lawyer, notary or other professional on a deal: the deals portal only.', 0, 110
WHERE NOT EXISTS (SELECT 1 FROM security_role WHERE code = 'LAWYER');

INSERT INTO role_permission (security_role_id, permission_id)
SELECT r.security_role_id, p.permission_id
FROM security_role r
JOIN permission p ON p.code = 'USE_DEALS_PORTAL'
WHERE r.code IN ('CUSTOMER', 'LAWYER')
  AND NOT EXISTS (SELECT 1 FROM role_permission rp WHERE rp.security_role_id = r.security_role_id AND rp.permission_id = p.permission_id);
