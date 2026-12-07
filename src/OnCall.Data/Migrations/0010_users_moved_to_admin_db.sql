-- Users now live in admin.db, so restoring oncall.db from a snapshot never brings back old users or passwords.
-- Startup copies them to admin.db before this runs (UserStore.CopyUsersFrom). Restoring a snapshot from before
-- this migration runs it again, which drops that snapshot's app_user.
DROP TABLE IF EXISTS app_user;
