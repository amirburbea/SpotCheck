-- SpotCheck PostgreSQL 18 Temporal Schema
-- Uses native WITHOUT OVERLAPS primary keys and PERIOD foreign keys.

CREATE EXTENSION IF NOT EXISTS btree_gist;

CREATE TABLE account (
  account_id      uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  oidc_subject text UNIQUE NOT NULL,
  display_name text,
  role         text NOT NULL DEFAULT 'user'
               CHECK (role IN ('owner', 'admin', 'user')),
  preferences  jsonb NOT NULL DEFAULT '{}'::jsonb,
  created_at   timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE hub_invite (
  code                   text PRIMARY KEY,
  created_by_account_id  uuid NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
  expires_at             timestamptz NOT NULL,
  redeemed_by_account_id uuid REFERENCES account(account_id) ON DELETE SET NULL,
  redeemed_at            timestamptz,
  created_at             timestamptz NOT NULL DEFAULT now()
);

CREATE INDEX idx_hub_invite_expires ON hub_invite (expires_at);

CREATE TABLE gym (
  gym_id                uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  created_by_account_id uuid REFERENCES account(account_id) ON DELETE SET NULL,
  name                  text NOT NULL,
  visibility            text NOT NULL DEFAULT 'hub'
                        CHECK (visibility IN ('hub', 'private')),
  wifi_ssid             text,
  latitude              double precision,
  longitude             double precision,
  geofence_radius_m     int NOT NULL DEFAULT 150 CHECK (geofence_radius_m > 0),
  notes                 text,
  archived_at           timestamptz,
  created_at            timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE account_gym (
  account_id      uuid NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
  gym_id          uuid NOT NULL REFERENCES gym(gym_id) ON DELETE CASCADE,
  is_favorite     boolean NOT NULL DEFAULT false,
  last_visited_at timestamptz,
  personal_notes  text,
  PRIMARY KEY (account_id, gym_id)
);

CREATE TABLE equipment_type (
  equipment_type text PRIMARY KEY,
  display_name   text NOT NULL,
  category       text NOT NULL
);

CREATE TABLE gym_equipment (
  equipment_id          uuid PRIMARY KEY DEFAULT gen_random_uuid(),
  gym_id                uuid NOT NULL REFERENCES gym(gym_id) ON DELETE CASCADE,
  equipment_type        text NOT NULL REFERENCES equipment_type(equipment_type),
  label                 text NOT NULL,
  quantity              int NOT NULL DEFAULT 1 CHECK (quantity >= 1),
  status                text NOT NULL DEFAULT 'available'
                        CHECK (status IN ('available', 'out_of_order')),
  notes                 text,
  updated_by_account_id uuid REFERENCES account(account_id) ON DELETE SET NULL,
  updated_at            timestamptz NOT NULL DEFAULT now()
);

CREATE TABLE training_block (
  account_id   uuid NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
  block_period daterange NOT NULL,
  name         text NOT NULL,
  goal_profile jsonb NOT NULL DEFAULT '{}'::jsonb,
  notes        text,
  PRIMARY KEY (account_id, block_period WITHOUT OVERLAPS)
);

CREATE TABLE workout_session (
  account_id           uuid NOT NULL REFERENCES account(account_id) ON DELETE CASCADE,
  session_period    tstzrange NOT NULL,
  gym_id            uuid REFERENCES gym(gym_id) ON DELETE SET NULL,
  status            text NOT NULL DEFAULT 'active'
                    CHECK (status IN ('active', 'completed', 'abandoned')),
  last_heartbeat_at timestamptz NOT NULL DEFAULT now(),
  summary           jsonb NOT NULL DEFAULT '{}'::jsonb,
  PRIMARY KEY (account_id, session_period WITHOUT OVERLAPS)
);

CREATE TABLE exercise_set (
  account_id         uuid NOT NULL,
  set_period      tstzrange NOT NULL,
  exercise_id     text NOT NULL,
  weight_kg       numeric(6, 2),
  target_reps     int,
  rpe             numeric(3, 1),
  camera_count    int NOT NULL DEFAULT 1,
  metrics_summary jsonb NOT NULL DEFAULT '{}'::jsonb,
  PRIMARY KEY (account_id, set_period WITHOUT OVERLAPS),
  FOREIGN KEY (account_id, PERIOD set_period)
    REFERENCES workout_session (account_id, PERIOD session_period)
);

CREATE TABLE exercise_rep (
  account_id        uuid NOT NULL,
  rep_period     tstzrange NOT NULL,
  rep_number     int NOT NULL CHECK (rep_number >= 1),
  eccentric_ms   int,
  concentric_ms  int,
  min_angle      numeric(6, 2),
  max_angle      numeric(6, 2),
  avg_confidence numeric(4, 3),
  form_flags     jsonb NOT NULL DEFAULT '[]'::jsonb,
  PRIMARY KEY (account_id, rep_period WITHOUT OVERLAPS),
  FOREIGN KEY (account_id, PERIOD rep_period)
    REFERENCES exercise_set (account_id, PERIOD set_period)
);

CREATE INDEX idx_gym_equipment_gym_status
  ON gym_equipment (gym_id, status);

CREATE INDEX idx_exercise_set_exercise
  ON exercise_set (account_id, exercise_id);
