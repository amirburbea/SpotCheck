-- Idempotent migration: add soft-delete (archive) column to gym so historical workouts keep their gym reference.
ALTER TABLE gym
  ADD COLUMN IF NOT EXISTS archived_at timestamptz;
