CREATE TABLE prices (
  region TEXT NOT NULL,
  steam_appid INTEGER NOT NULL,
  found INTEGER NOT NULL,
  title TEXT,
  url TEXT,
  current_retail TEXT,
  current_keyshops TEXT,
  historical_retail TEXT,
  historical_keyshops TEXT,
  currency TEXT,
  fetched_at INTEGER NOT NULL,
  PRIMARY KEY (region, steam_appid)
) WITHOUT ROWID;

CREATE INDEX prices_fetched ON prices(fetched_at);

CREATE TABLE ggdeals_budget (
  id INTEGER PRIMARY KEY CHECK (id = 1),
  remaining INTEGER,
  reset_at INTEGER NOT NULL DEFAULT 0,
  blocked_until INTEGER NOT NULL DEFAULT 0
);
