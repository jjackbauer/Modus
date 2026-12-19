use std::{fs,io::{BufRead, BufReader,Write},net::TcpListener,path::Path};

fn commit(path:&Path, n:u32) {
    let tmp = path.with_extension("next");
    let mut f = fs::File::create(&tmp).unwrap();
    write!(f, "{n}").unwrap();
    f.sync_all().unwrap();
    fs::rename(tmp,path).unwrap();
    fs::File::open(path.parent().unwrap()).unwrap().sync_all().unwrap();
}
fn main() {
    let path=Path::new("/data/count");
    if !path.exists() {commit(path,0);}
    let mut count:u32=fs::read_to_string(path).unwrap().parse().unwrap();
    let wasm=fs::read("/tmp/build/wasm32-unknown-unknown/debug/client.wasm").unwrap();
    let port=std::env::var("PORT").unwrap();
    for conn in TcpListener::bind(("127.0.0.1",port.parse::<u16>().unwrap())).unwrap().incoming() {
        let mut s=conn.unwrap();
        s.set_read_timeout(Some(std::time::Duration::from_secs(2))).unwrap();
        let mut req=String::new();
        let mut reader=BufReader::new(&s);
        if reader.read_line(&mut req).unwrap_or_default()==0 {continue;}
        let mut line=String::new();
        while let Ok(n)=reader.read_line(&mut line) {
            if n==0 || line.ends_with("\r\n\r\n") || line=="\r\n" {break;}
        }
        let mut code="200 OK";
        let (mime, bytes)=match req.split_whitespace().take(2).collect::<Vec<_>>().as_slice() {
            ["GET","/"]=>("text/html",include_bytes!("../../index.html").to_vec()),
            ["GET","/client.wasm"]=>("application/wasm",wasm.clone()),
            ["GET","/count"]=>("text/plain",count.to_string().into_bytes()),
            ["GET","/ready"] if fs::read_to_string(path).is_ok()=>("text/plain",b"ready".to_vec()),
            ["POST",action @ ("/add/1"|"/add/3")]=>{
                count+=if *action=="/add/1"{1}else{3};
                commit(path,count);
                ("text/plain",count.to_string().into_bytes())
            },
            _=>{code="404 Not Found"; ("text/plain",vec![])}
        };
        let _=write!(s,"HTTP/1.1 {code}\r\nContent-Type: {mime}\r\nContent-Length: {}\r\nConnection: close\r\n\r\n",bytes.len());
        let _=s.write_all(&bytes);
    }
}
#[test]
fn replace_is_durable() {
    let p=Path::new("/tmp/check-count");
    commit(p,7);
    commit(p,9);
    assert_eq!(fs::read_to_string(p).unwrap(),"9");
}
