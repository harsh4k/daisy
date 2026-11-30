\getenv fixture_password OLIVER_FIXTURE_DB_PASSWORD

create role oliver_fixture login password :'fixture_password';
alter database oliver_fixture owner to oliver_fixture;
