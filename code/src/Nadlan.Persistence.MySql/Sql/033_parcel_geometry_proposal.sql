-- 033 (was 034 on branch polygon-stage): re-scraped polygons waiting for an Admin (brief
-- AI/Remarks/CodingAgent-PolygonStageAndUpdate-2026-11-26.md, owner and Alon 2026-11-23/26). New tables only: the parcel
-- table itself does not change (owner, 2026-11-26).
--
-- Each Parcel's Cadastre stage lives in parcel_cadastre_stage, made by 032 (Cadastre records V2, live since 2026-11-29) with
-- the same columns this branch had: the polygon importer writes it (source Polygon: GETPST = InOperation, GETPSTKG =
-- SurveyPost, GETPSTKGPRO = PrePosting), the lawyer run too (source Lawyer). The newest sighting wins. Staff only.

-- A check of a Parcel already in GreekPlot that found something to decide (§3.3): the same KAEK with another polygon, another
-- KAEK at the point, or nothing there any more. A changed polygon never replaces ours by itself (OT/plot, Assets, work
-- requests and deals hang on the Parcel): an Admin accepts it (the normal polygon edit, the old one kept in the history) or
-- rejects it (only the decision is kept). A newer proposal for the same Parcel supersedes the pending one; at most one is
-- pending per Parcel (uq_parcel_geometry_proposal_pending).
CREATE TABLE parcel_geometry_proposal (
  parcel_geometry_proposal_id BIGINT NOT NULL AUTO_INCREMENT,
  parcel_id BIGINT NOT NULL,
  kind VARCHAR(16) NOT NULL COMMENT 'GeometryChanged | KaekMismatch | NotFound',
  status VARCHAR(12) NOT NULL DEFAULT 'Pending' COMMENT 'Pending | Accepted | Rejected | Superseded',
  kaek_seen VARCHAR(30) NULL COMMENT 'the KAEK the site answered at the point (NULL = nothing there)',
  stage_seen VARCHAR(16) NULL COMMENT 'the stage of the click request that was asked',
  geometry GEOMETRY SRID 4326 NULL COMMENT 'the Cadastre''s polygon (NULL for NotFound)',
  area_sqm DECIMAL(12,2) NULL COMMENT 'its area (planar, Greek grid): the official area if accepted',
  difference_sqm DECIMAL(12,2) NULL COMMENT 'symmetric difference with our polygon at the check, local metres',
  current_area_sqm DECIMAL(12,2) NULL COMMENT 'our polygon''s area at the check',
  parcel_updated_utc DATETIME(3) NOT NULL COMMENT 'the Parcel''s updated_utc at the check: saved since = compare again',
  seen_utc DATETIME(3) NOT NULL,
  created_utc DATETIME(3) NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  created_by_user_id BIGINT NULL,
  decided_utc DATETIME(3) NULL,
  decided_by_user_id BIGINT NULL COMMENT 'NULL with a decided_utc = superseded by a newer check',
  pending_parcel_id BIGINT AS (IF(status = 'Pending', parcel_id, NULL)) VIRTUAL COMMENT 'one pending proposal per Parcel',
  PRIMARY KEY (parcel_geometry_proposal_id),
  UNIQUE KEY uq_parcel_geometry_proposal_pending (pending_parcel_id),
  KEY ix_parcel_geometry_proposal_parcel (parcel_id, created_utc),
  KEY ix_parcel_geometry_proposal_status (status, created_utc),
  CONSTRAINT fk_parcel_geometry_proposal_parcel FOREIGN KEY (parcel_id) REFERENCES parcel (parcel_id) ON DELETE CASCADE,
  CONSTRAINT fk_parcel_geometry_proposal_created FOREIGN KEY (created_by_user_id) REFERENCES app_user (user_id) ON DELETE SET NULL,
  CONSTRAINT fk_parcel_geometry_proposal_decided FOREIGN KEY (decided_by_user_id) REFERENCES app_user (user_id) ON DELETE SET NULL,
  CONSTRAINT ck_parcel_geometry_proposal_kind CHECK (kind IN ('GeometryChanged', 'KaekMismatch', 'NotFound')),
  CONSTRAINT ck_parcel_geometry_proposal_status CHECK (status IN ('Pending', 'Accepted', 'Rejected', 'Superseded')),
  CONSTRAINT ck_parcel_geometry_proposal_stage CHECK (stage_seen IN ('InOperation', 'SurveyPost', 'PrePosting')),
  CONSTRAINT ck_parcel_geometry_proposal_shape CHECK (kind <> 'GeometryChanged' OR geometry IS NOT NULL)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4 COLLATE=utf8mb4_0900_ai_ci;
