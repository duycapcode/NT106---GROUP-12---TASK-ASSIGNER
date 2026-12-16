-- Bot "AI TaskFlow": tài khoản có sẵn để Trợ lý AI đăng câu trả lời vào mọi kênh chat nhóm
-- (Project_Messages.SendedByUser phải là một dòng trong public."Users", mà Users.User_Id lại
-- tham chiếu auth.users, nên bot cần một dòng trong auth.users).
--
-- - Không có mật khẩu và bị khoá đăng nhập (banned_until), không ai đăng nhập được bằng bot.
-- - Trigger on_auth_user_created tự tạo dòng public."Users" với Username = 'AI TaskFlow'.
-- - Id cố định, khớp với Ai:BotUserId trong appsettings.json.
-- - Chạy nhiều lần vẫn an toàn.

BEGIN;

INSERT INTO auth.users (
    instance_id, id, aud, role, email, encrypted_password,
    email_confirmed_at, raw_app_meta_data, raw_user_meta_data,
    created_at, updated_at, banned_until,
    confirmation_token, recovery_token, email_change_token_new, email_change,
    email_change_token_current, phone_change, phone_change_token, reauthentication_token,
    is_sso_user, is_anonymous
)
VALUES (
    '00000000-0000-0000-0000-000000000000', '00000000-0000-4000-a000-00000000a1a1',
    'authenticated', 'authenticated', 'ai-bot@taskflow.local', '',
    now(), '{"provider": "email", "providers": ["email"], "bot": true}'::jsonb,
    '{"username": "AI TaskFlow"}'::jsonb,
    now(), now(), '2999-01-01 00:00:00+00',
    '', '', '', '', '', '', '', '',
    false, false
)
ON CONFLICT (id) DO NOTHING;

-- Phòng khi trigger không chạy (vd. tạo bot trước khi có trigger)
INSERT INTO public."Users" ("User_Id", "Username", "Email")
VALUES ('00000000-0000-4000-a000-00000000a1a1', 'AI TaskFlow', 'ai-bot@taskflow.local')
ON CONFLICT ("User_Id") DO UPDATE SET "Username" = EXCLUDED."Username";

COMMIT;
