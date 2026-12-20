-- Private fixture only: interrupt the generator just after its first durable chunk.
ALTER TABLE demo_history.minute ADD CONSTRAINT stop_fixture CHECK (at < timestamptz '2023-03-08Z');
