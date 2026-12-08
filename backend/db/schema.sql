-- TRRS schema (MySQL 8.0+). The API runs this file at start-up; every statement is idempotent.
-- Statements are separated by a line containing only ";;" so the file can be split safely.

CREATE TABLE IF NOT EXISTS users (
  id            INT AUTO_INCREMENT PRIMARY KEY,
  username      VARCHAR(64)  NOT NULL UNIQUE,
  full_name     VARCHAR(128) NOT NULL,
  role          ENUM('admin','analyst','viewer') NOT NULL DEFAULT 'viewer',
  password_hash VARCHAR(255) NOT NULL,
  is_active     TINYINT(1)   NOT NULL DEFAULT 1,
  created_at    DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
;;
-- Recovery rules R1-R4. conditions_json holds [{fact, op, value}], value may be "$SettingName".
CREATE TABLE IF NOT EXISTS rules (
  id              INT AUTO_INCREMENT PRIMARY KEY,
  code            VARCHAR(16)  NOT NULL UNIQUE,
  name            VARCHAR(128) NOT NULL,
  priority        INT          NOT NULL,
  conditions_json JSON         NOT NULL,
  action          VARCHAR(32)  NOT NULL,
  is_active       TINYINT(1)   NOT NULL DEFAULT 1,
  updated_at      DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  updated_by      VARCHAR(64)  NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
;;
-- Engine thresholds (one row).
CREATE TABLE IF NOT EXISTS engine_settings (
  id            TINYINT PRIMARY KEY,
  settings_json JSON        NOT NULL,
  updated_at    DATETIME    NOT NULL DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP,
  updated_by    VARCHAR(64) NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
;;
-- Named test profiles: dataset conditions + runtime conditions + engine settings.
CREATE TABLE IF NOT EXISTS test_profiles (
  id           INT AUTO_INCREMENT PRIMARY KEY,
  name         VARCHAR(64)  NOT NULL UNIQUE,
  description  VARCHAR(512) NOT NULL,
  profile_json JSON         NOT NULL,
  is_builtin   TINYINT(1)   NOT NULL DEFAULT 0,
  created_at   DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
;;
CREATE TABLE IF NOT EXISTS datasets (
  id              INT AUTO_INCREMENT PRIMARY KEY,
  name            VARCHAR(128) NOT NULL,
  profile_name    VARCHAR(64)  NOT NULL,
  conditions_json JSON         NOT NULL,   -- DatasetConditions used to generate it
  runtime_json    JSON         NOT NULL,   -- default RuntimeConditions for runs on it
  volume          INT          NOT NULL,
  seed            INT          NOT NULL,
  status          ENUM('queued','generating','ready','failed','deleting') NOT NULL DEFAULT 'queued',
  tx_count        INT          NOT NULL DEFAULT 0,
  partner_count   INT          NOT NULL DEFAULT 0,
  scenario_counts JSON         NULL,
  generate_ms     BIGINT       NULL,
  write_ms        BIGINT       NULL,
  error           TEXT         NULL,
  created_by      VARCHAR(64)  NULL,
  created_at      DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
;;
-- Internal ledger. truth_* columns are the mock partner's knowledge; truth_scenario is the label
-- used only for scoring. The engine never reads them as facts.
CREATE TABLE IF NOT EXISTS transactions (
  dataset_id             INT         NOT NULL,
  id                     INT         NOT NULL,
  reference              VARCHAR(40) NOT NULL,
  idempotency_key        CHAR(32)    NOT NULL,
  channel                ENUM('Transfer','Card','Pos','Wallet') NOT NULL,
  amount_kobo            BIGINT      NOT NULL,
  status                 ENUM('Pending','Success','Failed','Reversed') NOT NULL,
  debited                TINYINT(1)  NOT NULL,
  created_at             DATETIME    NOT NULL,
  truth_scenario         VARCHAR(32) NOT NULL,
  truth_final            ENUM('None','Pending','Success','Failed','Timeout') NOT NULL,
  truth_known_at         DATETIME    NULL,
  truth_never_confirmed  TINYINT(1)  NOT NULL DEFAULT 0,
  truth_transient_until  DATETIME    NULL,
  PRIMARY KEY (dataset_id, id),
  KEY ix_tx_status   (dataset_id, status),
  KEY ix_tx_scenario (dataset_id, truth_scenario),
  KEY ix_tx_ref      (dataset_id, reference)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
;;
CREATE TABLE IF NOT EXISTS partner_records (
  dataset_id      INT         NOT NULL,
  id              INT         NOT NULL,
  partner         VARCHAR(32) NOT NULL,
  reference       VARCHAR(48) NOT NULL,
  reference_norm  VARCHAR(48) GENERATED ALWAYS AS (UPPER(TRIM(TRIM(LEADING '''' FROM TRIM(reference))))) STORED,
  amount_kobo     BIGINT      NOT NULL,
  status          ENUM('None','Pending','Success','Failed','Timeout') NOT NULL,
  settlement_date DATE        NOT NULL,
  late_delivery   TINYINT(1)  NOT NULL DEFAULT 0,  -- 1 = arrives in the T+2 file
  truth_tx_id     INT         NULL,
  PRIMARY KEY (dataset_id, id),
  KEY ix_pr_norm (dataset_id, reference_norm)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
;;
CREATE TABLE IF NOT EXISTS sweeps (
  id           INT AUTO_INCREMENT PRIMARY KEY,
  name         VARCHAR(128) NOT NULL,
  dataset_id   INT          NULL,
  parameter    VARCHAR(64)  NOT NULL,
  values_json  JSON         NOT NULL,
  parameter2   VARCHAR(64)  NULL,
  values2_json JSON         NULL,
  repeats      INT          NOT NULL DEFAULT 1,
  base_json    JSON         NOT NULL,
  status       ENUM('queued','running','done','failed') NOT NULL DEFAULT 'queued',
  created_by   VARCHAR(64)  NULL,
  created_at   DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
;;
-- One replay of a dataset under one parameter set, with its scored metrics.
CREATE TABLE IF NOT EXISTS experiment_runs (
  id                  INT AUTO_INCREMENT PRIMARY KEY,
  dataset_id          INT          NOT NULL,
  sweep_id            INT          NULL,
  label               VARCHAR(128) NOT NULL,
  status              ENUM('queued','running','done','failed') NOT NULL DEFAULT 'queued',
  engine_json         JSON         NOT NULL,
  runtime_json        JSON         NOT NULL,
  rules_json          JSON         NOT NULL,
  sweep_values_json   JSON         NULL,
  metrics_json        JSON         NULL,
  rsr                 DOUBLE NULL,
  recon_f1            DOUBLE NULL,
  recon_precision     DOUBLE NULL,
  recon_recall        DOUBLE NULL,
  exception_precision DOUBLE NULL,
  prmi                DOUBLE NULL,
  mtrt_minutes        DOUBLE NULL,
  wrong_reversals     INT    NULL,
  exceptions_raised   INT    NULL,
  status_queries      BIGINT NULL,
  load_ms             BIGINT NULL,
  sim_ms              BIGINT NULL,
  persist_ms          BIGINT NULL,
  persisted           TINYINT(1) NOT NULL DEFAULT 0,
  error               TEXT   NULL,
  created_by          VARCHAR(64) NULL,
  created_at          DATETIME NOT NULL DEFAULT CURRENT_TIMESTAMP,
  finished_at         DATETIME NULL,
  KEY ix_run_dataset (dataset_id),
  KEY ix_run_sweep   (sweep_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
;;
-- Final state of every transaction a run acted on. Transactions absent here were reconciled with no action.
CREATE TABLE IF NOT EXISTS run_tx_outcomes (
  run_id             INT NOT NULL,
  tx_id              INT NOT NULL,
  final_status       ENUM('Pending','Success','Failed','Reversed') NOT NULL,
  resolved_by        VARCHAR(16) NULL,
  requery_count      INT NOT NULL,
  last_partner       VARCHAR(16) NOT NULL,
  escalated          TINYINT(1) NOT NULL,
  blocked            TINYINT(1) NOT NULL,
  reconciled         TINYINT(1) NOT NULL,
  missing_at_partner TINYINT(1) NOT NULL,
  detected_at        DATETIME NULL,
  resolved_at        DATETIME NULL,
  correct            TINYINT(1) NOT NULL,
  PRIMARY KEY (run_id, tx_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
;;
-- The idempotency key is unique per run: a second reversal with the same key is rejected by the database too.
CREATE TABLE IF NOT EXISTS recovery_actions (
  id              BIGINT AUTO_INCREMENT PRIMARY KEY,
  run_id          INT NOT NULL,
  tx_id           INT NOT NULL,
  action          VARCHAR(32) NOT NULL,
  rule_code       VARCHAR(16) NOT NULL,
  idempotency_key VARCHAR(40) NOT NULL,
  at              DATETIME NOT NULL,
  UNIQUE KEY ux_action_key (run_id, idempotency_key),
  KEY ix_action_tx (run_id, tx_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
;;
CREATE TABLE IF NOT EXISTS reconciliation_batches (
  id              INT AUTO_INCREMENT PRIMARY KEY,
  run_id          INT NOT NULL,
  settlement_date DATE NOT NULL,
  checked         INT NOT NULL,
  matched         INT NOT NULL,
  matched_absent  INT NOT NULL,
  mismatched      INT NOT NULL,
  missing         INT NOT NULL,
  orphans         INT NOT NULL,
  pending_excluded INT NOT NULL,
  carried_forward INT NOT NULL,
  duration_ms     DOUBLE NOT NULL,
  run_at          DATETIME NOT NULL,
  KEY ix_batch_run (run_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
;;
CREATE TABLE IF NOT EXISTS exception_cases (
  id                BIGINT AUTO_INCREMENT PRIMARY KEY,
  run_id            INT NOT NULL,
  tx_id             INT NULL,
  partner_reference VARCHAR(48) NULL,
  type              ENUM('UnknownStatus','Mismatch','Orphan') NOT NULL,
  priority          ENUM('Medium','High') NOT NULL,
  rule_code         VARCHAR(16) NOT NULL,
  raised_at         DATETIME NOT NULL,
  evidence          VARCHAR(255) NOT NULL,
  justified         TINYINT(1) NOT NULL,
  status            ENUM('Open','Resolved') NOT NULL DEFAULT 'Open',
  resolution        VARCHAR(32) NULL,
  resolution_note   VARCHAR(512) NULL,
  resolved_by       VARCHAR(64) NULL,
  resolved_at       DATETIME NULL,
  KEY ix_exc_run (run_id, status, type),
  KEY ix_exc_tx  (run_id, tx_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
;;
CREATE TABLE IF NOT EXISTS audit_logs (
  id        BIGINT AUTO_INCREMENT PRIMARY KEY,
  run_id    INT NULL,
  at        DATETIME NOT NULL,
  actor     VARCHAR(64) NOT NULL,
  action    VARCHAR(32) NOT NULL,
  tx_id     INT NULL,
  detail    VARCHAR(255) NOT NULL,
  KEY ix_audit_tx (run_id, tx_id)
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
;;
-- Background jobs (dataset generation, runs, sweeps) so the UI can poll progress.
CREATE TABLE IF NOT EXISTS jobs (
  id          CHAR(32)    PRIMARY KEY,
  kind        VARCHAR(32) NOT NULL,
  title       VARCHAR(255) NOT NULL,
  status      ENUM('queued','running','done','failed') NOT NULL DEFAULT 'queued',
  progress    DOUBLE      NOT NULL DEFAULT 0,
  message     VARCHAR(512) NULL,
  ref_id      INT         NULL,
  created_by  VARCHAR(64) NULL,
  created_at  DATETIME    NOT NULL DEFAULT CURRENT_TIMESTAMP,
  finished_at DATETIME    NULL
) ENGINE=InnoDB DEFAULT CHARSET=utf8mb4
