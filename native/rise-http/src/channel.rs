//! A `WebSocket` that stays open, for what a service tells by itself.

use std::sync::Arc;
use std::time::Duration;

use futures_util::future::{select, Either};
use futures_util::{SinkExt, StreamExt};
use tokio_tungstenite::connect_async;
use tokio_tungstenite::tungstenite::Message;

const OPEN_PATIENCE: Duration = Duration::from_secs(15);

/// What happened to the channel.
#[derive(Debug)]
pub enum ChannelHappened {
    Said(String),
    /// It ended by itself, or could not be opened.
    Lost,
}

pub(crate) type Tell = Arc<dyn Fn(ChannelHappened) + Send + Sync>;

/// Tells in order, on a thread that may wait for what is done with it.
async fn tell_all(tell: &Tell, happened: ChannelHappened) {
    let tell = Arc::clone(tell);
    let _ = tokio::task::spawn_blocking(move || tell(happened)).await;
}

pub(crate) async fn follow(url: String, ping: String, every: Duration, tell: Tell) {
    talk(&url, &ping, every, &tell).await;
    tell_all(&tell, ChannelHappened::Lost).await;
}

/// Returns when it is over.
async fn talk(url: &str, ping: &str, every: Duration, tell: &Tell) {
    let opening = tokio::time::timeout(OPEN_PATIENCE, connect_async(url));
    let Ok(Ok((mut line, _))) = opening.await else {
        return;
    };
    let mut pings = tokio::time::interval(every);
    // The first one is due at once.
    pings.tick().await;
    let mut was_heard = true;
    loop {
        let heard = {
            let tick = std::pin::pin!(pings.tick());
            match select(line.next(), tick).await {
                Either::Left((message, _)) => Some(message),
                Either::Right(_) => None,
            }
        };
        match heard {
            Some(Some(Ok(message))) => {
                was_heard = true;
                match message {
                    Message::Text(text) => {
                        tell_all(tell, ChannelHappened::Said(text.to_string())).await;
                    }
                    Message::Close(_) => return,
                    _ => {}
                }
            }
            Some(_) => return,
            None => {
                // A ping is answered. Without that the network has gone, which nothing else tells.
                if !std::mem::take(&mut was_heard) {
                    return;
                }
                if line.send(Message::text(ping)).await.is_err() {
                    return;
                }
            }
        }
    }
}
