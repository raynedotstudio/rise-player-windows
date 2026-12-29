//! Prints how loud a process and its children play, each tenth of a second: `hear <process id>`.
use rise_system::hearing::{Hearing, REMEMBERED};

fn main() {
    let process = std::env::args().nth(1).and_then(|id| id.parse().ok());
    let Some(hearing) = process.and_then(Hearing::of_process) else {
        println!("cannot listen");
        return;
    };
    let mut samples = [[0.0; REMEMBERED]; 2];
    for _ in 0..30 {
        std::thread::sleep(std::time::Duration::from_millis(100));
        let count = hearing.newest(&mut samples);
        let loudest = samples[0].iter().fold(0.0_f32, |a, b| a.max(b.abs()));
        println!("{count} {loudest:.4}");
    }
}
